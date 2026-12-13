using Flevert.Core;

namespace Flevert.Media;

/// <summary>
/// <c>Small file for voice</c>: writes <c>&lt;name&gt; (voice).mp3</c> beside the recording, one channel at 48 kbit/s,
/// enough for speech and about 22 MB an hour, without the rumble below 80 Hz that a voice does not have. A result that is
/// not smaller than the original is no use, so the file is skipped and nothing is written.
/// </summary>
public sealed class AudioVoiceSmall : IOperation
{
    internal const string NotSmallerMessage = "This recording is already small: a version for voice would not be smaller.";

    private const int BitsPerSecond = 48_000;

    private readonly Ffmpeg _ffmpeg;

    internal AudioVoiceSmall(Ffmpeg ffmpeg) => _ffmpeg = ffmpeg;

    internal static IEnumerable<IMenuOperation> Create(Ffmpeg ffmpeg) => [new AudioVoiceSmall(ffmpeg)];

    public string Id => "audio.voice-small";

    public string MenuPath => "Small file for voice";

    public IReadOnlyCollection<string> Extensions => MediaJob.AudioExtensions;

    // Light work for one core, as AudioConvert.
    public int MaxParallel => Environment.ProcessorCount;

    public Task<string> RunAsync(string inputPath, CancellationToken ct) => RunAsync(inputPath, null, ct);

    public async Task<string> RunAsync(string inputPath, IProgress<FileProgress>? progress, CancellationToken ct)
    {
        var info = await _ffmpeg.ProbeAsync(inputPath, ct).ConfigureAwait(false);
        var audio = info.MainAudio ?? throw new MediaException(MediaException.NoSoundMessage);
        // At most the original: anything larger is thrown away.
        var inputBytes = new FileInfo(inputPath).Length;
        var estimate = Math.Min(MediaJob.Bytes(info.Duration, BitsPerSecond), inputBytes);
        var desired = MediaJob.Beside(inputPath, " (voice).mp3");
        MediaJob.RequireSpace(desired, estimate);
        string[] options =
        [
            "-map", $"0:{audio.Index}", .. MediaJob.MetadataOptions(info, [audio]), "-af", "highpass=f=80", "-ac", "1",
            "-c:a", "libmp3lame", "-b:a", "48k",
        ];
        return await OutputPath.WriteAtomicallyAsync(desired, async (temp, token) =>
        {
            await _ffmpeg.EncodeAsync(inputPath, options, temp, "mp3", info.Duration, MediaJob.MaxOutputBytes(inputPath, estimate, desired),
                MediaJob.Percent(progress), token).ConfigureAwait(false);
            // Thrown before the output is committed: WriteAtomicallyAsync deletes the temporary file.
            var outputBytes = new FileInfo(temp).Length;
            if (outputBytes >= inputBytes)
                throw new OperationSkippedException(NotSmallerMessage);
            OutputNote.AddSizes(inputBytes, outputBytes);
        }, ct).ConfigureAwait(false);
    }
}
