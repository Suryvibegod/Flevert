# Todo: công cụ video và âm thanh thêm (v1.5.0)

Plan: [plan.md](plan.md). Spec: [docs/specs/media.md](../../docs/specs/media.md), từ mục "v1.5.0". Nhánh `feat/media-tools`.

**Xong của mỗi công cụ (T1–T11)**, ngoài điều kiện riêng: test viết trước và thấy đỏ; chạy với ffmpeg thật, kiểm output bằng ffprobe; GPS không còn trong output video; `50%off.<đuôi>` ra đúng tên; playlist HLS và danh sách concat giả bị từ chối, không ghi gì; lỗi giữa chừng không để lại file dở.

Chạy test của một task: `dotnet test tests/Flevert.Media.Tests --filter "FullyQualifiedName~<TênTests>"`.

## Nền

- [x] **T0 Nền** (457b114): menu thứ hai, nhiều input và lượt chỉ đo trong `Ffmpeg`, file rỗng cho từng công cụ, bộ cài biết khóa `Flevert.VideoTools`.

## Công cụ

- [x] **T1 Trim** (`video.trim-30`, `-60`, `audio.trim-30`, `-60`; `MediaTrim.cs`): giữ 30 s và 60 s đầu; đoạn 00:10–00:40 dài 30,0 ± 0,1 s. Video luôn mã hóa lại. Cần: T0.
- [x] **T2 Ô hỏi thời điểm của Trim** (`video.trim`, `audio.trim`; `MediaTrimAsk.cs`): chỉ nhận chữ số, `:` và `.`; ngoài [0, thời lượng] thì báo ngay trong ô nhập; một câu trả lời cho cả lô; ô nhập có tên trợ năng. Cần: T0, T1 để chạy trọn đường.
- [x] **T3 Rotate** (`video.rotate-right`, `-left`, `-180`; `VideoRotate.cs`): MP4/MOV/M4V/3GP giữ nguyên gói video (trùng hash) và đổi đúng góc, kể cả video quay dọc; nguồn khác ra MP4 đúng chiều. Cần: T0.
- [x] **T4 Remove sound** (`video.mute`; `VideoMute.cs`): không còn luồng âm thanh, gói video giữ nguyên; video không có tiếng → skipped. Cần: T0.
- [x] **T5 Save a frame as JPG** (`video.frame-jpg`; `VideoFrame.cs`): một JPG của khung giữa video, đúng chiều, HDR được tone-map. Cần: T0.
- [x] **T6 Make volume even** (`video.normalize`, `audio.normalize`; `MediaNormalize.cs`): output đạt −16 ± 1 LUFS (đo lại bằng `ebur128`); video không bị mã hóa lại. Cần: T0.
- [x] **T7 Merge videos** (`video.merge`; `VideoMerge.cs`): ba clip khác cỡ, fps, có và không có tiếng ra một video dài bằng tổng ± 0,2 s, theo thời điểm quay; không có demuxer concat trong dòng lệnh (test đọc dòng lệnh); tối đa 50 file và 12 giờ; một file → lỗi rõ. Cần: T0.
- [x] **T8 Merge into one file** (`audio.merge`; `AudioMerge.cs`): như T7, ra `.m4a`. Cần: T0.
- [x] **T9 Send by** (`video.share-email`, `-whatsapp`, `-messenger`; `VideoShare.cs`): output dưới 18 / 16 / 25 × 1 000 000 byte; mỗi giới hạn ghi nguồn và ngày kiểm. Cần: T0.
- [x] **T10 Cut silence at start and end** (`audio.trim-silence`; `AudioTrimSilence.cs`): audio có 2 s im lặng ở hai đầu ra đúng phần có tiếng; khoảng lặng ở giữa giữ nguyên; không dùng `areverse`. Cần: T0.
- [x] **T11 Small file for voice** (`audio.voice-small`; `AudioVoiceSmall.cs`): `<tên> (voice).mp3`, một kênh, 48 kbit/s. Cần: T0.

## Menu và gộp

- [x] **T12 Icon**: icon Fluent (MIT) cho mọi mục tầng trên mới, sinh bằng `scripts/make-menu-icons.py` (ghim SHA256), đọc được trên menu sáng và tối. Cần: T0.
- [x] **T13 Test menu** (`MediaMenuTests`): hai menu video và menu âm thanh đúng bố cục và thứ tự trong spec, mỗi menu ≤ 16 mục với mọi đuôi, mục nào cũng có icon; menu thứ hai chỉ hiện với Shift. Cần: T1–T12.
- [ ] **T14 Gộp và chạy đủ test**: các nhánh `mt/*` vào `feat/media-tools`; build không cảnh báo, `dotnet format` mã 0, năm project Core/Image/Pdf/Media/Ocr xanh, chạy lần lượt khi không agent nào khác đang build. Công cụ nào chưa đạt thì bỏ khỏi menu và khỏi README/CHANGELOG. Cần: T13.

### Điểm dừng: đủ tính năng
- [ ] Mọi tiêu chí trong "Success Criteria (v1.5.0)" có test hoặc có bước kiểm ở dưới.

## Trước release (một lần)

- [ ] **T15 MenuProbe** trên Explorer thật: `list` và `list --shift` cho một video và một file âm thanh; mỗi menu ≤ 16 mục, "more video tools" chỉ có ở `--shift`. Sau đó `flevert.exe uninstall-menu`.
- [ ] **T16 `scripts/test-installer.ps1`** trên máy sạch: cài mới, nâng cấp từ 1.4.0, gỡ không để lại menu nào.
- [ ] **T17 `flevert.exe` thật** (bản publish): chạy từng công cụ với một và nhiều file, có Cancel; hộp thoại Trim; xem video đã xoay trong trình xem của Windows.
- [ ] **T18 Đo tốc độ**, ghi số vào đây: xoay không mã hóa lại ≤ 2 s cho 400 MB; trim 30 s ≤ 2× thời gian thực; bộ nhớ khi ghép clip 4K; khởi động lạnh (`scripts/measure-startup.ps1`) không chậm hơn 1.4.0.
- [ ] **T19 Ba review bối cảnh trống, chỉ đọc** (code-reviewer, security-auditor, doubt-driven) của mọi thay đổi từ v1.4.0; ghi từng finding và quyết định vào đây; sửa, rồi một reviewer gộp kiểm lại tới khi không còn Critical/High/Required.
- [ ] README (chuyển bảng "Coming in 1.5.0" ở "Coming next" lên các bảng menu), CHANGELOG và ADR khớp với bản phát hành; CI xanh ba lần; phát hành theo [docs/RELEASING.md](../../docs/RELEASING.md).

## Ghi chú khi gộp (2026-12-14)

- **Công cụ ảnh và Keep pages…** nằm cùng nhánh, yêu cầu ở [picture-tools.md](../../docs/specs/picture-tools.md): Clean up page photo, Resize, Make square, Photos on one A4 page, Keep pages…, `.jfif`/`.jpe`.
- **Chưa có ai mở** hộp thoại Trim và Keep pages…; chưa chạy công cụ nào từ menu Explorer. Làm ở T15–T17.
- **Send by:** giữ số của spec. Trang trợ giúp của WhatsApp nay ghi 64 MB cho video gửi trong app (16 MB là của Business Platform); Messenger được báo nâng lên 100 MB từ 4/2025 nhưng không có trang chính thức. Cần quyết: giữ số thấp cho chắc, hay nâng. Sửa một số trong `ShareTarget`, spec và test.
- **Merge videos:** video có clip xen kẽ (interlaced) đổi cỡ hình giữa chừng vẫn có thể mất đoạn mà không báo; khoảng 50 clip 4K có thể vượt trần 4 GB (20 clip đo được 2,5 GB), khi đó báo ghép ít hơn.
- **Rotate** (MP4/MOV chép nguyên gói) giữ SEI của H.264: clip AVCHD được đóng lại thành MP4 có thể còn toạ độ bên trong luồng hình; chỉ Remove hidden info và Remove sound bỏ phần này.
- **`ExternalTool` giữ 1 MB đầu của stderr, không phải cuối:** bản ghi có trên khoảng 6.000 quãng lặng, hoặc file sinh hàng nghìn cảnh báo, bị từ chối với thông báo rõ (Cut silence, Make volume even). Sửa đúng là giữ phần cuối.
- **`VideoEncoding.ToneMap`** (có từ 1.3.0) làm sáng vùng trung gian của HDR: xám 128 thành khoảng 170. Áp dụng cho mọi chuyển đổi HDR; nên đo và chỉnh riêng.
- Khi nhiều agent chạy cùng lúc, ffmpeg đứng 10–60 s lúc khởi động, không dùng CPU; chưa rõ nguyên nhân (nghi quét virus DLL). Chạy riêng thì không gặp.
