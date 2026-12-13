namespace Flevert.Core.Tests;

[Collection(nameof(SequentialBatchTests))]
public sealed class BatchTests
{
    private static readonly TimeSpan Idle = TimeSpan.FromMilliseconds(400);

    [Fact]
    public async Task Single_invocation_leads_and_yields_its_own_files()
    {
        await using var leader = await Batch.LeadOrJoinAsync(UniqueOp(), [@"C:\a.txt", @"C:\b.txt"], Idle, CancellationToken.None);

        Assert.NotNull(leader);
        Assert.Equal([@"C:\a.txt", @"C:\b.txt"], await DrainAsync(leader));
    }

    [Fact]
    public async Task Fifty_concurrent_invocations_yield_exactly_one_leader_with_every_file()
    {
        var op = UniqueOp();
        ThreadPool.GetMinThreads(out var workers, out var io);
        // Each invocation is a separate process in production; enough threads keeps this in-process simulation faithful.
        ThreadPool.SetMinThreads(Math.Max(workers, 120), io);
        try
        {
            var joins = await Task.WhenAll(Enumerable.Range(0, 50).Select(i =>
                Task.Run(() => Batch.LeadOrJoinAsync(op, [$@"C:\ảnh {i}.jpg"], Idle, CancellationToken.None))));

            var leader = Assert.Single(joins, j => j is not null)!;
            await using (leader)
                Assert.Equal(Enumerable.Range(0, 50).Select(i => $@"C:\ảnh {i}.jpg").Order(), (await DrainAsync(leader)).Order());
        }
        finally
        {
            ThreadPool.SetMinThreads(workers, io);
        }
    }

    [Fact]
    public async Task File_arriving_while_the_leader_is_still_processing_joins_the_running_batch()
    {
        var op = UniqueOp();
        await using var leader = (await Batch.LeadOrJoinAsync(op, [@"C:\first.txt"], Idle, CancellationToken.None))!;
        var seen = new List<string>();

        await foreach (var file in leader.ReadAllAsync(CancellationToken.None))
        {
            seen.Add(file);
            if (file == @"C:\first.txt")
            {
                // Simulates a slow conversion: the late file arrives after both the idle window and the minimum lifetime.
                await Task.Delay(TimeSpan.FromSeconds(2.5));
                Assert.Null(await Batch.LeadOrJoinAsync(op, [@"C:\late.txt"], Idle, CancellationToken.None));
            }
        }

        Assert.Equal([@"C:\first.txt", @"C:\late.txt"], seen);
    }

    [Fact]
    public async Task A_parallel_consumer_keeps_the_batch_open_while_a_file_it_took_is_still_running()
    {
        // The parallel runner asks for the next file while the first one is still converting; the queue is then empty
        // and nothing is "held", but the batch must stay open until the running file is done.
        var op = UniqueOp();
        await using var leader = (await Batch.LeadOrJoinAsync(op, [@"C:\first.txt"], Idle, CancellationToken.None))!;
        var seen = new List<string>();
        Task? converting = null;
        var joined = false;

        await foreach (var file in leader.ReadAllAsync(CancellationToken.None))
        {
            seen.Add(file);
            if (file != @"C:\first.txt")
                continue;

            leader.ReportRunning(1);
            converting = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(2.5));
                var late = await Batch.LeadOrJoinAsync(op, [@"C:\late.txt"], Idle, CancellationToken.None);
                joined = late is null;
                if (late is not null)
                    await late.DisposeAsync();
                leader.ReportRunning(0);
            });
        }

        await converting!;
        Assert.True(joined, "the late file started a second batch");
        Assert.Equal([@"C:\first.txt", @"C:\late.txt"], seen);
    }

    [Fact]
    public async Task Different_operations_never_share_a_batch()
    {
        var (opA, opB) = (UniqueOp(), UniqueOp());

        await using var a = await Batch.LeadOrJoinAsync(opA, [@"C:\a.txt"], Idle, CancellationToken.None);
        await using var b = await Batch.LeadOrJoinAsync(opB, [@"C:\b.txt"], Idle, CancellationToken.None);

        Assert.Equal([@"C:\a.txt"], await DrainAsync(a!));
        Assert.Equal([@"C:\b.txt"], await DrainAsync(b!));
    }

    [Fact]
    public async Task Invocation_after_a_batch_closed_starts_a_new_batch()
    {
        var op = UniqueOp();
        await using (var first = await Batch.LeadOrJoinAsync(op, [@"C:\first.txt"], Idle, CancellationToken.None))
            await DrainAsync(first!);

        await using var second = await Batch.LeadOrJoinAsync(op, [@"C:\second.txt"], Idle, CancellationToken.None);

        Assert.Equal([@"C:\second.txt"], await DrainAsync(second!));
    }

    [Fact]
    public async Task Paths_survive_the_pipe_byte_for_byte_including_lone_surrogates()
    {
        var op = UniqueOp();
        var odd = "C:\\x\uD800y.txt";
        await using var leader = (await Batch.LeadOrJoinAsync(op, [@"C:\a.txt"], Idle, CancellationToken.None))!;

        Assert.Null(await Batch.LeadOrJoinAsync(op, [odd, ""], Idle, CancellationToken.None));

        Assert.Equal([@"C:\a.txt", odd], await DrainAsync(leader));
    }

    [Fact]
    public async Task Client_that_disconnects_without_sending_does_not_end_or_break_the_batch()
    {
        var op = UniqueOp();
        var leader = (await Batch.LeadOrJoinAsync(op, [@"C:\a.txt"], Idle, CancellationToken.None))!;

        using (var rogue = new System.IO.Pipes.NamedPipeClientStream(".", Batch.PipeName(op),
                   System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous))
            await rogue.ConnectAsync(2000);
        await Task.Delay(100);

        Assert.Null(await Batch.LeadOrJoinAsync(op, [@"C:\b.txt"], Idle, CancellationToken.None));
        Assert.Equal([@"C:\a.txt", @"C:\b.txt"], await DrainAsync(leader));
        await leader.DisposeAsync(); // must not throw
    }

    [Fact]
    public async Task Files_beyond_the_batch_limit_are_refused_so_their_sender_works_alone()
    {
        var op = UniqueOp();
        var many = Enumerable.Range(0, Batch.MaxFilesPerBatch - 1).Select(i => $@"C:\f{i}.txt").ToList();
        await using var leader = (await Batch.LeadOrJoinAsync(op, many, Idle, CancellationToken.None))!;

        await using var overflow = await Batch.LeadOrJoinAsync(op, [@"C:\x.txt", @"C:\y.txt"], Idle, CancellationToken.None);

        Assert.NotNull(overflow);
        Assert.Equal([@"C:\x.txt", @"C:\y.txt"], await DrainAsync(overflow));
        Assert.Equal(many.Count, (await DrainAsync(leader)).Count);
    }

    [Fact]
    public async Task A_full_reply_reaches_a_sender_that_reads_it_late()
    {
        // Disconnecting discards what the client has not read yet, and a lost "Full" would make the sender retry for 10 s.
        // Unbuffered pipes prevent that (a write completes only once read); this guards against adding buffers.
        var name = $"flevert-test-{Guid.NewGuid():N}";
        System.IO.Pipes.NamedPipeServerStream Create() => Batch.CreateServer(name);
        var many = Enumerable.Range(0, Batch.MaxFilesPerBatch).Select(i => $@"C:\f{i}.txt").ToList();
        await using var leader = BatchLeader.Start(Create, Create(), many, Idle, onClosed: () => { });

        using var client = new System.IO.Pipes.NamedPipeClientStream(".", name,
            System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
        await client.ConnectAsync(5000);
        await Batch.WritePathsAsync(client, [@"C:\x.txt"], CancellationToken.None);
        await Task.Delay(300);

        var reply = new byte[1];
        Assert.Equal(1, await client.ReadAsync(reply));
        Assert.Equal(Batch.Full, reply[0]);
    }

    [Fact]
    public async Task An_untrusted_sender_gets_its_refusal_promptly()
    {
        // The sender writes its paths before reading; on the unbuffered pipe a leader that writes "Refused" without
        // reading first leaves both sides waiting for each other until the 2 s timeout, and the sender never sees it.
        var name = $"flevert-test-{Guid.NewGuid():N}";
        System.IO.Pipes.NamedPipeServerStream Create() => Batch.CreateServer(name);
        await using var leader = BatchLeader.Start(Create, Create(), [@"C:\a.txt"], Idle, onClosed: () => { }, isTrusted: _ => false);

        using var client = new System.IO.Pipes.NamedPipeClientStream(".", name,
            System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
        await client.ConnectAsync(5000);
        // Without the fix both sides wait for the leader's 2 s timeout, so this deadline fails it; no stopwatch needed.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
        await Batch.WritePathsAsync(client, [@"C:\x.txt"], deadline.Token);
        var reply = new byte[1];
        var read = await client.ReadAsync(reply, deadline.Token);

        Assert.Equal(1, read);
        Assert.Equal(Batch.Refused, reply[0]);
    }

    [Fact]
    public void An_empty_or_corrupt_pipe_secret_is_regenerated()
    {
        using var dir = new TempDir();
        var path = dir.Combine("pipe.key");
        File.WriteAllText(path, "");

        var secret = Batch.ReadOrCreateSecret(path);

        Assert.Matches("^[0-9A-F]{32}$", secret);
        Assert.Equal(secret, Batch.ReadOrCreateSecret(path));
    }

    [Fact]
    public void Batch_keys_live_in_a_folder_only_this_user_system_and_admins_can_open()
    {
        using var dir = new TempDir();
        var keys = Path.Combine(dir.Path, "pipes");

        Batch.ReadOrCreateSecret(Path.Combine(keys, "op.key"));

        using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
        var allowed = new[]
        {
            me.User!.Value, "S-1-5-18", "S-1-5-32-544",
        };
        var rules = new DirectoryInfo(keys).GetAccessControl()
            .GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier))
            .Cast<System.Security.AccessControl.FileSystemAccessRule>();
        Assert.All(rules, r => Assert.Contains(r.IdentityReference.Value, allowed));
    }

    [Fact]
    public async Task Clients_that_connect_and_vanish_at_any_moment_do_not_wedge_the_leader()
    {
        var op = UniqueOp();
        var leader = (await Batch.LeadOrJoinAsync(op, [@"C:\a.txt"], Idle, CancellationToken.None))!;
        var name = Batch.PipeName(op);

        // Some of these land before the listener has started waiting, some between connections.
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(async () =>
        {
            using var rogue = new System.IO.Pipes.NamedPipeClientStream(".", name,
                System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
            try { await rogue.ConnectAsync(1000); }
            catch (TimeoutException) { }
        })));

        Assert.Null(await Batch.LeadOrJoinAsync(op, [@"C:\b.txt"], Idle, CancellationToken.None));
        var drained = DrainAsync(leader);
        Assert.Same(drained, await Task.WhenAny(drained, Task.Delay(TimeSpan.FromSeconds(10))));
        Assert.Equal([@"C:\a.txt", @"C:\b.txt"], await drained);
        await leader.DisposeAsync();
    }

    [Fact]
    public async Task A_client_that_vanished_before_the_leader_started_listening_does_not_wedge_it()
    {
        // Deterministic version of the race: the client connects and closes before the first WaitForConnection.
        var name = $"flevert-test-{Guid.NewGuid():N}";
        System.IO.Pipes.NamedPipeServerStream Create() => new(name, System.IO.Pipes.PipeDirection.InOut, 1,
            System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
        var server = Create();
        using (var rogue = new System.IO.Pipes.NamedPipeClientStream(".", name,
                   System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous))
            await rogue.ConnectAsync(1000);

        var leader = BatchLeader.Start(Create, server, [@"C:\a.txt"], Idle, onClosed: () => { });

        // The replacement instance must still accept a well-behaved sender.
        using (var client = new System.IO.Pipes.NamedPipeClientStream(".", name,
                   System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous))
        {
            await client.ConnectAsync(5000);
            await Batch.WritePathsAsync(client, [@"C:\b.txt"], CancellationToken.None);
            var reply = new byte[1];
            Assert.Equal(1, await client.ReadAsync(reply));
            Assert.Equal(Batch.Accepted, reply[0]);
        }

        var drained = DrainAsync(leader);
        Assert.Same(drained, await Task.WhenAny(drained, Task.Delay(TimeSpan.FromSeconds(10))));
        Assert.Equal([@"C:\a.txt", @"C:\b.txt"], await drained);
        await leader.DisposeAsync();
    }

    [Fact]
    public async Task A_client_that_connects_and_stays_silent_does_not_block_others()
    {
        var op = UniqueOp();
        await using var leader = (await Batch.LeadOrJoinAsync(op, [@"C:\a.txt"], Idle, CancellationToken.None))!;
        using var silent = new System.IO.Pipes.NamedPipeClientStream(".", Batch.PipeName(op),
            System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
        await silent.ConnectAsync(2000);

        Assert.Null(await Batch.LeadOrJoinAsync(op, [@"C:\b.txt"], Idle, CancellationToken.None));
        Assert.Equal([@"C:\a.txt", @"C:\b.txt"], await DrainAsync(leader));
    }

    [Fact]
    public async Task A_leader_whose_consumer_stopped_no_longer_accepts_files()
    {
        var op = UniqueOp();
        await using var leader = (await Batch.LeadOrJoinAsync(op, [@"C:\a.txt"], Idle, CancellationToken.None))!;
        using var cancel = new CancellationTokenSource();
        await foreach (var _ in leader.ReadAllAsync(cancel.Token))
            break; // the consumer stops early, as on Cancel
        await Task.Delay(200);

        await using var late = await Batch.LeadOrJoinAsync(op, [@"C:\late.txt"], Idle, CancellationToken.None);

        Assert.NotNull(late);
        Assert.Equal([@"C:\late.txt"], await DrainAsync(late));
    }

    [Fact]
    public async Task The_batch_key_changes_once_a_batch_has_closed()
    {
        var op = UniqueOp();
        var before = Batch.PipeName(op);
        await using (var leader = await Batch.LeadOrJoinAsync(op, [@"C:\a.txt"], Idle, CancellationToken.None))
            await DrainAsync(leader!);

        Assert.NotEqual(before, Batch.PipeName(op));
    }

    [Fact]
    public async Task A_batch_still_ends_when_closing_work_throws_an_unexpected_exception()
    {
        // Key rotation sets ACLs, which can throw InvalidOperationException or NotSupportedException, not only IO errors.
        var name = $"flevert-test-{Guid.NewGuid():N}";
        var server = new System.IO.Pipes.NamedPipeServerStream(name, System.IO.Pipes.PipeDirection.InOut, 1,
            System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
        var leader = BatchLeader.Start(server, [@"C:\a.txt"], Idle, onClosed: () => throw new InvalidOperationException("ACL"));

        var drained = DrainAsync(leader);

        Assert.Same(drained, await Task.WhenAny(drained, Task.Delay(TimeSpan.FromSeconds(10))));
        Assert.Equal([@"C:\a.txt"], await drained);
        await leader.DisposeAsync();
    }

    // Recreating the instance fails when another process took the name in between: a newer flevert.exe leading a batch with
    // the same key (rotating would strand its followers) or another account (which must not crash the leader).
    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    public async Task A_leader_that_lost_its_pipe_name_finishes_without_rotating_the_key(Type error)
    {
        var name = $"flevert-test-{Guid.NewGuid():N}";
        var server = new System.IO.Pipes.NamedPipeServerStream(name, System.IO.Pipes.PipeDirection.InOut, 1,
            System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
        using (var rogue = new System.IO.Pipes.NamedPipeClientStream(".", name,
                   System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous))
            await rogue.ConnectAsync(1000); // vanishes before the first wait, forcing a replacement
        var rotated = false;
        System.IO.Pipes.NamedPipeServerStream Taken() => throw (Exception)Activator.CreateInstance(error, "name taken")!;

        var leader = BatchLeader.Start(Taken, server, [@"C:\a.txt"], Idle, onClosed: () => rotated = true);

        var drained = DrainAsync(leader);
        Assert.Same(drained, await Task.WhenAny(drained, Task.Delay(TimeSpan.FromSeconds(10))));
        Assert.Equal([@"C:\a.txt"], await drained);
        Assert.False(rotated);
        await leader.DisposeAsync();
    }

    [Fact]
    public async Task Connections_that_never_deliver_a_message_do_not_keep_the_batch_open()
    {
        var op = UniqueOp();
        var leader = (await Batch.LeadOrJoinAsync(op, [@"C:\a.txt"], Idle, CancellationToken.None))!;
        var name = Batch.PipeName(op);
        using var stop = new CancellationTokenSource();
        var pester = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                using var rogue = new System.IO.Pipes.NamedPipeClientStream(".", name,
                    System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
                try { await rogue.ConnectAsync(100); }
                catch (TimeoutException) { }
                await Task.Delay(150);
            }
        });

        var drained = DrainAsync(leader);
        var closedInTime = drained == await Task.WhenAny(drained, Task.Delay(TimeSpan.FromSeconds(4)));
        await stop.CancelAsync();
        await pester;
        await drained;
        await leader.DisposeAsync();

        Assert.True(closedInTime, "the batch stayed open while a client kept connecting without sending");
    }

    [Fact]
    public void Securing_the_app_data_folder_never_throws()
    {
        // Runs after followers were acknowledged; a crash here would lose their files.
        var ex = Record.Exception(() => SecureDirectory.TrySecure("bad\0name"));

        Assert.Null(ex);
    }

    [Fact]
    public async Task A_closing_batch_leaves_a_key_that_another_batch_already_replaced()
    {
        var op = UniqueOp();
        var leader = (await Batch.LeadOrJoinAsync(op, [@"C:\a.txt"], Idle, CancellationToken.None))!;
        var newer = new string('A', 32);
        File.WriteAllText(Batch.SecretPath(op), newer); // as if this batch's key had been rotated and a new batch started

        await DrainAsync(leader);
        await leader.DisposeAsync();

        Assert.Equal(newer, File.ReadAllText(Batch.SecretPath(op)));
    }

    [Fact]
    public async Task A_joining_process_that_finds_the_name_free_while_its_leader_collects_hands_its_file_to_that_leader()
    {
        // The leader of a join is replacing its pipe instance: the name is free for a moment, and a process of its
        // selection takes it. That process must give the name back and join, not report its file left out.
        var op = UniqueOp();
        var leaderStamp = ProcessStamp.Self; // running, so its open record says it still collects
        Directory.CreateDirectory(Path.GetDirectoryName(Batch.RecordPath(op))!);
        File.WriteAllText(Batch.RecordPath(op), new JoinRecord(Open: true, leaderStamp, LatestClose: null, []).Format());
        try
        {
            var follower = Batch.LeadOrJoinOneOutputAsync(
                op, [@"C:\b.txt"], Idle, new ProcessStamp(leaderStamp.Id, leaderStamp.Created.AddSeconds(0.2)), _ => [],
                CancellationToken.None);
            await Task.Delay(500);
            Assert.False(follower.IsCompleted, "the process gave up on a batch that was still collecting");

            await using var leader = (await Batch.LeadOrJoinOneOutputAsync(
                op, [@"C:\a.txt"], Idle, leaderStamp, _ => [], CancellationToken.None))!;
            var drained = DrainAsync(leader);

            Assert.Null(await follower);
            Assert.Equal([@"C:\a.txt", @"C:\b.txt"], await drained);
            Assert.False(leader.LeavesOut);
        }
        finally
        {
            File.Delete(Batch.RecordPath(op));
        }
    }

    [Fact]
    public async Task A_process_of_a_cancelled_join_that_arrives_afterwards_is_accounted_for_not_left_out()
    {
        // The user cancelled the join while a process of the selection was still starting: when it runs, its file must
        // not bring a "left out" notification.
        var op = UniqueOp();
        var leaderStamp = ProcessStamp.Self;
        try
        {
            var leader = (await Batch.LeadOrJoinOneOutputAsync(op, [@"C:\a.txt"], Idle, leaderStamp, _ => [], CancellationToken.None))!;
            await using (leader)
            {
                using var cancel = new CancellationTokenSource();
                await cancel.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                {
                    await foreach (var _ in leader.ReadAllAsync(cancel.Token))
                    {
                    }
                });
                await leader.MarkCancelledAsync();
            }

            Assert.True(Batch.ReadRecord(op)!.Cancelled);
            var straggler = new ProcessStamp(leaderStamp.Id + 1, leaderStamp.Created.AddSeconds(0.2));
            await using var late = await Batch.LeadOrJoinOneOutputAsync(op, [@"C:\b.txt"], Idle, straggler, _ => [], CancellationToken.None);

            Assert.NotNull(late);
            Assert.True(late.AccountedFor);
            Assert.False(late.LeavesOut);
        }
        finally
        {
            File.Delete(Batch.RecordPath(op));
        }
    }

    [Fact]
    public async Task A_join_cancelled_before_it_closes_writes_its_record_cancelled_as_it_closes()
    {
        // Without waiting for MarkCancelledAsync: between the close and that second write, a process of the selection that
        // ran would read a record not cancelled, and bring a "left out" notification.
        var op = UniqueOp();
        try
        {
            var leader = (await Batch.LeadOrJoinOneOutputAsync(op, [@"C:\a.txt"], Idle, ProcessStamp.Self, _ => [], CancellationToken.None))!;
            await using (leader)
            {
                using var cancel = new CancellationTokenSource();
                await cancel.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                {
                    await foreach (var _ in leader.ReadAllAsync(cancel.Token))
                    {
                    }
                });
            }

            Assert.True(Batch.ReadRecord(op)!.Cancelled);
        }
        finally
        {
            File.Delete(Batch.RecordPath(op));
        }
    }

    [Fact]
    public async Task A_join_that_was_not_cancelled_still_reports_a_late_file_left_out()
    {
        // The control for the test above: the same straggler, after a join that ran.
        var op = UniqueOp();
        var leaderStamp = ProcessStamp.Self;
        try
        {
            var leader = (await Batch.LeadOrJoinOneOutputAsync(op, [@"C:\a.txt"], Idle, leaderStamp, _ => [], CancellationToken.None))!;
            await using (leader)
                await DrainAsync(leader);

            Assert.False(Batch.ReadRecord(op)!.Cancelled);
            var straggler = new ProcessStamp(leaderStamp.Id + 1, leaderStamp.Created.AddSeconds(0.2));
            await using var late = await Batch.LeadOrJoinOneOutputAsync(op, [@"C:\b.txt"], Idle, straggler, _ => [], CancellationToken.None);

            Assert.NotNull(late);
            Assert.True(late.LeavesOut);
            Assert.False(late.AccountedFor);
        }
        finally
        {
            File.Delete(Batch.RecordPath(op));
        }
    }

    [Fact]
    public async Task A_refused_process_of_a_join_still_collecting_keeps_its_key_and_hands_its_file_over()
    {
        // A leader that had just let go of a connection could not be identified, which counted as a refusal; the process
        // then replaced the key, the rest of the selection followed the new key to a name nobody served, and the leader
        // gave up after 30 s with most files "not reaching Flevert in time" (3 of 60 runs of 100 processes under load).
        var op = UniqueOp();
        var leaderStamp = ProcessStamp.Self; // running, so its open record says it still collects
        var key = Batch.ReadOrCreateSecret(Batch.SecretPath(op));
        File.WriteAllText(Batch.RecordPath(op), new JoinRecord(Open: true, leaderStamp, LatestClose: null, []).Format());
        try
        {
            var replies = AnswerAsync(Batch.PipeName(op), Batch.Refused, Batch.Accepted);

            var follower = Batch.LeadOrJoinOneOutputAsync(
                op, [@"C:\b.txt"], Idle, new ProcessStamp(leaderStamp.Id, leaderStamp.Created.AddSeconds(0.2)), _ => [],
                CancellationToken.None);

            Assert.Same(follower, await Task.WhenAny(follower, Task.Delay(TimeSpan.FromSeconds(20))));
            Assert.Null(await follower);
            Assert.Equal([[@"C:\b.txt"], [@"C:\b.txt"]], await replies);
            Assert.Equal(key, File.ReadAllText(Batch.SecretPath(op)));
        }
        finally
        {
            File.Delete(Batch.RecordPath(op));
        }
    }

    [Fact]
    public async Task A_refused_process_of_a_join_nobody_collects_moves_to_a_new_key_and_leads()
    {
        // The control for the test above: with no batch of its own being collected, whoever answers the name is in the
        // way, and a fresh key gets the selection past it.
        var op = UniqueOp();
        var key = Batch.ReadOrCreateSecret(Batch.SecretPath(op));
        try
        {
            var replies = AnswerAsync(Batch.PipeName(op), Batch.Refused);

            await using var leader = await Batch.LeadOrJoinOneOutputAsync(
                op, [@"C:\a.txt"], Idle, ProcessStamp.Self, _ => [], CancellationToken.None);

            Assert.NotNull(leader);
            Assert.False(leader.LeavesOut);
            Assert.NotEqual(key, File.ReadAllText(Batch.SecretPath(op)));
            await replies;
        }
        finally
        {
            File.Delete(Batch.RecordPath(op));
        }
    }

    [Fact]
    public async Task A_leader_that_let_go_before_it_could_be_identified_is_tried_again_not_taken_for_a_stranger()
    {
        // Windows names no server for a pipe its server has disconnected (error 233), and a busy leader lets go of a sender
        // it has waited 2 s for. That is nobody answering, not somebody else: the key stays, and the next try delivers.
        var op = UniqueOp();
        var name = Batch.PipeName(op);
        var key = File.ReadAllText(Batch.SecretPath(op));
        var leader = Task.Run(async () =>
        {
            await using var server = Batch.CreateServer(name);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            for (var dropped = 0; dropped < 8; dropped++)
            {
                await server.WaitForConnectionAsync(limit.Token);
                server.Disconnect();
            }

            await server.WaitForConnectionAsync(limit.Token);
            var files = await Batch.ReadPathsAsync(server, limit.Token);
            await server.WriteAsync(new[] { Batch.Accepted }, limit.Token);
            server.Disconnect();
            return files;
        });

        var follower = await Batch.LeadOrJoinAsync(op, [@"C:\b.txt"], Idle, CancellationToken.None);

        Assert.Null(follower);
        Assert.Equal([@"C:\b.txt"], await leader);
        Assert.Equal(key, File.ReadAllText(Batch.SecretPath(op)));
    }

    /// <summary>Holds a pipe name as a leader would and gives each sender in turn the next of <paramref name="answers"/>.</summary>
    /// <returns>What each sender sent.</returns>
    private static async Task<List<string[]>> AnswerAsync(string name, params byte[] answers)
    {
        var received = new List<string[]>();
        await using var server = Batch.CreateServer(name);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (var answer in answers)
        {
            await server.WaitForConnectionAsync(limit.Token);
            received.Add(await Batch.ReadPathsAsync(server, limit.Token));
            await server.WriteAsync(new[] { answer }, limit.Token);
            server.Disconnect();
        }

        return received;
    }

    private static async Task<List<string>> DrainAsync(BatchLeader leader)
    {
        var files = new List<string>();
        await foreach (var file in leader.ReadAllAsync(CancellationToken.None))
            files.Add(file);
        return files;
    }

    private static string UniqueOp() => $"test.{Guid.NewGuid():N}";
}
