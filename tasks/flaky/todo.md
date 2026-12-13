# Test nhạy thời gian: plan và todo

Mục tiêu (HANDOFF việc 1): các test dưới đây không còn đỏ khi máy/CI tải nặng, mà vẫn bắt được đúng lỗi chúng canh. Không nới lỏng test bằng cách bỏ kiểm tra, tăng timeout vô hạn hay `Skip`; sửa nguyên nhân (đua trong test, hoặc lỗi thật trong mã).

Log CI gốc của từng lỗi được tải về lúc lập plan (2026-11-01); số run ghi bên dưới để tải lại bằng `gh run view <run> --attempt <n> --log-failed`.

Máy dev không có WSL: test chỉ chạy Linux được kiểm bằng CI trên PR. Agent chỉ chạy test liên quan trong worktree của mình; bộ đầy đủ năm project chạy lần lượt một lần trước khi gộp, khi không agent nào build/test.

## Việc

| # | Test | Nền | Lỗi CI | Agent |
|---|---|---|---|---|
| T1 | `PdfSplitTests.A_page_held_open_in_qpdfs_folder_for_a_moment_is_waited_for` | Linux | release 40136568955 a1: `DirectoryNotFoundException '/proc/<pid>/fd/<n>'` trong `ReleaseAfterTheLastCopyAsync`: thư mục tạm chỉ là fd, đóng xong là mất | split |
| T2 | `PdfMergeTests.Cancelling_stops_qpdf_and_leaves_no_partial_file` (và mẫu giống ở Rotate/Compress/StripMetadata) | Linux | CI 40142926381 a1, 40121733246: "No exception was thrown", qpdf xong trước khi hủy | cancel-qpdf |
| T3 | `PdfWorkerTests.A_page_that_never_finishes_is_stopped_and_reported_within_the_stall_window` | Linux | CI 40130224702 a1 | worker |
| T4 | `PdfHardeningTests` bomb-image / `pdf.compress` (lượt qpdf đầy đủ quá giờ → "ok" thay "skipped") | Linux | CI 40130224702 a1 | hardening |
| T5 | `ProcessBatchIntegrationTests.A_hundred_processes_of_a_joining_operation_give_one_file` | Windows | CI 40130230119 a1: tiến trình [94] không đạt | batch |
| T6 | `PdfMakeSearchableTests.Cancel_while_tesseract_reads…` còn một tesseract; `TesseractTests.Cancelling_long_run…`; `PinnedInputTests` make-searchable/image.to-text (Linux) | Windows/Linux | CI 40130230119 a2, 40122855731 | ocr-cancel |

Tiêu chí xong mỗi việc: nguyên nhân ghi rõ (đua trong test hay lỗi mã); test vẫn đỏ trên lỗi nó canh (kiểm RED khi rẻ); chạy riêng test đó nhiều lần (≥ 20 lần khi nhanh) và dưới tải CPU đạt; build và `dotnet format --verify-no-changes` đạt.

Tiêu chí xong cả đợt: năm project xanh chạy lần lượt; CI trên PR đạt ba lượt chạy cùng lúc trên cùng commit (như kiểm release).

## Ghi chú kết quả (2026-11-01)

Sáu agent song song, mỗi agent một worktree; các commit gộp vào nhánh `fix/flaky-tests`.

- **T1 — lỗi test.** Trên Linux, Linux cho xóa file đang mở, nên split xong ngay sau lần chép cuối và đóng fd; helper vẫn đọc `/proc/<pid>/fd/<n>` (có thể là fd của file khác). Helper giờ theo dõi thư mục `.flevert-*.partial` bằng tên thật và nhả trang khi thư mục đã mất. Windows không có đua này.
- **T2 — lỗi test.** Bốn test hủy qpdf (Merge, Rotate, Compress, StripMetadata) hủy bằng timer 500 ms: Linux merge xong trước; trên Windows timer luôn rơi vào lượt đếm trang, nên bước ghi chưa bao giờ bị hủy; Compress/StripMetadata dùng file quá trần trang. Thêm hook nội bộ `Qpdf.AfterStart`, helper `CancelWhenQpdfRuns` hủy đúng khi qpdf của bước ghi khởi động, input chạy 15–22 s nếu không hủy. RED: qpdf bỏ qua token → 4 test đỏ. 10/10 xanh.
- **T3 — lỗi test.** Assert cuối `Assert.Empty(Workers())` đếm worker của `PinnedInputTests` (chỉ chạy trên Linux, thiếu collection `WorkerProcesses`). Thêm collection; cũng che `PdfHardeningTests.cs:180`. RED bằng cách bỏ collection của PdfToImagesTests.
- **T4 — sản phẩm có ngân sách thời gian chủ ý.** Hai ca bomb-image/bomb-content × pdf.compress: lượt qpdf đầy đủ có ngân sách 10 s + 1 s/MB (chống bom giải nén); runner Linux nhanh làm xong trong ngân sách → "ok" (nhỏ hơn 1,6 %), máy chậm hết ngân sách → lượt dự phòng → "skipped". Test chấp nhận `OkOrSkipped` cho riêng hai ca này, và chỉ nhận "skipped" khi đã hết ngân sách. Giữ nguyên giới hạn bắt treo. Ghi nhận nhỏ chưa sửa: thông báo "already compact" khi chỉ lượt dự phòng không nhỏ hơn.
- **T5 — lỗi sản phẩm.** Máy tải nặng làm tiến trình tạo các flevert cách nhau 2,7 s; leader coi phần sau là selection khác (`ChainGap` 2 s), ghép 51/100 file và báo 49 file "left out". Sửa `JoinGate`: quãng ≤ 10 s (`StartingChainGap`) vẫn cùng selection nếu có tiến trình trước quãng chưa giao file; leader lấy danh sách tiến trình ngay khi bắt đầu (`Survey()`), không để tiến trình chết sớm bị bỏ qua. ADR-0007 cập nhật. 30/30 trên 4 nhân. **Còn mở:** trên một bản build trung gian, 3/60 lượt leader nhận 19 file rồi chờ 30 s, 80 file "did not reach in time" (nghi follower đổi batch key sau một "refused" giả trong `LeadOrJoinOneOutputAsync`); 40 lượt có trace không tái hiện. Nếu CI gặp lại thì điều tra.
- **T6 — lỗi sản phẩm (một phần).** `TerminateProcess` chỉ bắt đầu kết thúc tiến trình; `HasExited` theo exit code nên `ExternalTool` có thể trả về khi tesseract vẫn giữ file/bộ nhớ. `ExternalTool` giờ chờ cả handle (`EndedAsync`), test RED cố định bằng ping bị giữ bởi debugger. Agent bị dừng trước khi báo cáo; phần dọn test chưa commit (bỏ chờ 5 s trong `ChildrenStillRunningAsync`) không được lấy. `TesseractTests.Cancelling_long_run…` và `PinnedInputTests` Linux chưa được xác nhận riêng.

### Bộ test đầy đủ trên `fix/flaky-tests` (chạy lần lượt, máy rảnh)

Core 541, Pdf 1454, Media 225, Ocr 38 đạt. Image lượt đầu đỏ 1: `FramesTests.An_animation_whose_expanded_frames_exceed_the_area_limit_is_refused_before_expanding` "took 6.26 s" (giới hạn 5 s); chạy riêng 5/5 đạt trong 40 ms, chạy lại cả project 291 đạt. Ứng viên test nhạy thời gian mới (nhiều khả năng do các bài encode cùng project chiếm CPU); chưa sửa.

## Sau khi gộp (rà lại ngày 2026-12-13)

[PR #8](https://github.com/Suryvibegod/Flevert/pull/8) đã squash-merge vào main ngày 2026-11-07 (65a729a). Đợt rà này chỉ đọc mã, log CI và lịch sử git; **không build, không chạy test**. Mục nào ghi "theo đọc mã" là chưa được chứng minh bằng lượt chạy.

### CI từ 2026-11-01

- Ba lượt cùng lúc trên 888c523 (cùng cây với 65a729a): 41330470716 và 41330478657 xanh ngay; **41330481414 đỏ ở lượt đầu trên Windows, xanh sau khi chạy lại job lỗi.** Danh sách run và ô kiểm của PR chỉ hiện "success"; phải xem `gh run view 41330481414 --attempt 1 --log-failed`. Tiêu chí "ba lượt xanh" vì vậy chỉ đạt nhờ chạy lại.
- Sau khi gộp: một lượt push lên main (42339466866) và năm lượt PR dependabot, đều xanh ngay lượt đầu trên cả hai job.
- Không lỗi nào trong T1–T6, ca 100 tiến trình hay `FramesTests` tái hiện. Nhưng mới khoảng 10 lượt Windows và 9 lượt Linux trên cây đã sửa: quá ít để kết luận, vì ca 3/60 chỉ xuất hiện chừng một lần trong 20 lượt.

### Hai test đỏ mới (Windows, 41330481414 lượt 1), chưa điều tra

| # | Test | Lỗi |
|---|---|---|
| T7 | `OutputPathTests.WriteDirectoryAtomically_stops_waiting_for_the_rename_when_cancelled` (Core) | `OutputPathTests.cs:570`: 2,31 s so với giới hạn 1,5 s tính từ lúc hủy (hủy sau 200 ms). fb6c06f đã "bỏ thời gian" khỏi hai test folder-output, test này vẫn còn đồng hồ. |
| T8 | `VideoConvertTests.Cancelling_a_batch_waits_for_ffmpeg_and_its_partial_output_to_be_cleaned_up` (Media) | `VideoConvertTests.cs:255`: `Assert.False(running.IsCompleted)` thấy Runner đã trả về trước khi thao tác tới điểm dừng. |

Giả thuyết cho T8 (theo đọc mã): Runner bỏ một thao tác đã hủy sau `StopGrace` 2 s (`Runner.cs:221`), còn `ExternalTool` từ 0f1e733 chờ ffmpeg kết thúc hẳn rồi mới ném `OperationCanceledException`; runner chậm thì quá 2 s, Runner trả về trước. Nếu đúng thì đây là tương tác giữa bản sửa T6 và `StopGrace`, cần quyết định ở mã chứ không chỉ ở test. Việc đầu tiên: chạy riêng test này nhiều lần dưới tải CPU trên Windows.

### T5: ca hiếm 3/60 là lỗi sản phẩm, không chỉ là test

Theo đọc mã, giả thuyết cũ đứng vững và cơ chế kẹt là tất định một khi có một "Refused":

- Follower trong `LeadOrJoinOneOutputAsync` nhận `Refused` lần đầu thì gọi `TryRotateSecret` rồi thử lại (`Batch.cs:131-134`).
- Leader chỉ nghe trên tên pipe đã lấy lúc bắt đầu (`() => CreateServer(name)`, `Batch.cs:99`) và không đọc lại khóa; follower thì đọc lại khóa ở mỗi vòng (`Batch.cs:65-66`). Sau khi khóa đổi, mọi follower chưa giao file chuyển sang tên pipe không ai phục vụ và lặp tới hạn 60 s.
- Leader chờ hết `HoldLimit` 30 s rồi báo tất cả "did not reach Flevert in time", không ghép gì: đúng triệu chứng 19 file nhận, 80 file báo thiếu. Kết quả an toàn (không có file sai hay file dở) nhưng người dùng trên máy tải nặng có thể gặp.
- Chưa rõ nguồn của `Refused` giả. Ứng viên: `Batch.cs:395-396` trả `Refused` khi không đọc được PID phía server (`PipePeer.ServerProcessId` trả 0), kể cả khi leader vừa ngắt một client bị đói; phía leader cũng coi mọi lỗi kiểm tra peer là không tin cậy.
- Hướng sửa cần cân nhắc: trả `Retry` thay `Refused` khi không đọc được PID hoặc pipe đã ngắt; không đổi khóa khi record còn mở và leader còn chạy. Tái hiện rẻ, không cần đua: khởi động một leader ghép, ghi đè file khóa (như `BatchTests.cs:414`), rồi khởi động một follower.
- ADR-0007 (dòng 112) và chú thích ở `JoinRulesTests.cs:52` mô tả rằng khi khóa đã đổi, tiến trình vẫn chờ pipe của leader và file được ghép; mã hiện tại không làm vậy.

### `FramesTests` area-limit: nguyên nhân cụ thể hơn "encode chiếm CPU"

Test đo 5 s quanh `Op("image.to-webp").RunAsync(...)`, tức một `BudgetedOperation` dùng `MemoryBudget.Shared` của cả tiến trình (`BudgetedOperation.cs:20`). Theo đọc mã, ước lượng của file bom đủ lớn để xin gần hết ngân sách, nên nó xếp hàng sau các thao tác ảnh của những lớp test chạy song song rồi mới tới phần kiểm 40 ms. Sửa đúng: không đo thời gian chờ hàng (đo thao tác không qua ngân sách hoặc dùng ngân sách riêng), hoặc đưa test vào collection `SequentialTimingTests` đã có; không nới 5 s. Ghi nhận về sản phẩm: một file chắc chắn bị từ chối vẫn xếp hàng lấy ngân sách trước khi bị từ chối.

### T6: phần còn lại

- `PinnedInputTests` trên Linux không phải lỗi hủy/thời gian: các thao tác cần tesseract đã được lọc khỏi danh sách từ babc579 (`PinnedInputTests.cs:127-128`), job Linux xanh ở mọi lượt sau đó. Coi như xong.
- `TesseractTests.Cancelling_long_run…` xanh ở mọi lượt CI từ khi sửa, nhưng chưa được chạy lặp ≥ 20 lần dưới tải theo tiêu chí ở trên.
- Kiểm RED của `ExternalToolEndTests` chỉ có trong commit message (agent bị dừng trước khi báo cáo).
- Phần dọn test chưa commit (bỏ chờ 5 s trong `ChildrenStillRunningAsync`, +10/−35 dòng ở ba file test Pdf) chỉ còn trong worktree `.claude/worktrees/agent-a4766677a8572b9b7` trên máy dev chính; không áp thẳng lên main được, muốn lấy thì làm lại bằng tay. Phần đã commit của worktree đó trùng 0f1e733.
- `EndedAsync` chờ handle không có giới hạn thời gian; nếu Windows không kết thúc được tool thì chỉ `StopGrace` của Runner chặn lại. Chủ ý theo chú thích trong mã, ghi lại để biết.

### Kết quả sửa (2026-12-13 và 14, nhánh `fix/join-key-and-timing-tests`)

- **T5, ca hiếm: đã sửa ở sản phẩm.** Nguồn của `Refused` giả đã xác nhận: khi leader vừa ngắt pipe, `GetNamedPipeServerProcessId` trả 0 (lỗi 233). Nay trả `Retry`; và follower bị từ chối không đổi khóa khi record còn mở và leader còn chạy. Test mới đỏ trên mã cũ (follower kẹt quá 20 s; ca "ngắt pipe" đỏ 6/6), xanh 10/10 dưới tải. Chưa chạy lại vòng 60 lượt 100 tiến trình.
- **T7: test.** Giới hạn 1,5 s đo máy chậm chứ không đo hành vi; nay 10 s, so với 30 s nếu bỏ qua lệnh hủy. Đỏ khi vòng chờ bỏ qua token.
- **T8: test; nguyên nhân nhiều khả năng, chưa tái hiện tự nhiên.** Hủy tới dừng chỉ mất 38–177 ms khi đo dưới tải. Giả lập kết thúc chậm 2,5 s thì đỏ đúng như CI vì `StopGrace` 2 s. Test nay đặt `StopGrace` 5 phút; sản phẩm giữ 2 s.
- **`FramesTests`: xác nhận.** Giữ ngân sách chung 3 s làm test lâu 3000 ms, ngân sách riêng 23 ms. Test dùng ngân sách riêng, giữ giới hạn 5 s.
- Còn mở: `TesseractTests.Cancelling_long_run…` chưa chạy lặp dưới tải; đếm CI để kết luận.

### T2: phạm vi test hủy qpdf

Hook `Qpdf.AfterStart` là internal, chỉ test đặt, không đổi hành vi sản phẩm. Hủy rơi vào lúc qpdf của bước ghi vừa khởi động, nên với Merge/Rotate/Compress phần "không để lại file dở" gần như hiển nhiên: test chứng minh token được truyền và qpdf bị kill kịp, chưa chứng minh dọn file khi hủy giữa lúc ghi. Nếu cần, thêm biến thể hủy khi file `.flevert-*.partial` xuất hiện. Chưa xác nhận trên Linux rằng input 1.000.000 object giữ qpdf bận hơn 3 s.
