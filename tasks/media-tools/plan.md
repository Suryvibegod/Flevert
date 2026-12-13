# Plan: công cụ video và âm thanh thêm (v1.5.0)

Spec: [docs/specs/media.md](../../docs/specs/media.md), từ mục "v1.5.0". Todo: [todo.md](todo.md). Nhánh `feat/media-tools`, lập ngày 2026-12-14 theo `planning-and-task-breakdown`.

## Tổng quan

v1.5.0 thêm bảy công cụ video vào menu thứ hai "Flevert: more video tools" (chỉ hiện khi giữ Shift, vì menu đầu đã đủ 16 mục) và năm công cụ âm thanh vào menu âm thanh sẵn có. Tất cả chạy trên ffmpeg của v1.3.0, với cùng giới hạn và whitelist; không thêm thư viện.

## Quyết định kiến trúc

- **Nền trước, công cụ sau.** Commit nền 457b114 có sẵn menu thứ hai (`MenuCascade.VideoTools`, khóa `shell\Flevert.VideoTools`, `installer/Flevert.iss`), nhiều input trong một lệnh ffmpeg (Merge), lượt chỉ đo (`MeasureAsync`: âm lượng, khoảng lặng), và một file rỗng cho mỗi công cụ, đã đăng ký theo thứ tự menu trong `MediaOperations`.
- **Mỗi công cụ một file, một worktree** (`mt/<tên>`), nên làm song song được. Không nhánh công cụ nào sửa file chung (`MediaOperations.cs`, `Ffmpeg.cs`, `MediaJob.cs`, `VideoEncoding.cs`, `MediaMenuTests.cs`); cần sửa thì báo, và sửa lúc gộp.
- **Không có cửa sổ tùy chọn.** Hộp thoại duy nhất là ô nhập thời điểm của Trim. Vì vậy không có Trim "Fast", Rotate "Re-encode" hay chọn vị trí khung hình (spec, "Đã quyết khi làm").
- **Công cụ chưa xong thì không có mục menu**: hàm `Create` của nó trả về rỗng, bản gộp vẫn dùng được.

## Phụ thuộc

```
T0 nền (457b114)
 ├── T1 trim ── T2 ô hỏi thời điểm (dùng MediaTrim.RunAsync của T1)
 ├── T3 rotate · T4 mute · T5 frame · T6 normalize
 ├── T7 merge video · T8 merge audio
 ├── T9 send by · T10 cắt khoảng lặng · T11 file giọng nói
 └── T12 icon
        └── T13 test menu (cần mọi công cụ) ── T14 gộp + chạy đủ test ── T15–T19 trước release
```

T1 đến T12 làm song song. T2 viết theo chữ ký của `MediaTrim.RunAsync` ở nền, chỉ kiểm trọn đường sau khi T1 gộp.

## Rủi ro

| Rủi ro | Mức | Cách giảm |
|---|---|---|
| File độc đi qua công cụ mới (nhất là Merge: nhiều input) | Cao | Mỗi input một `-i file:` với cùng whitelist, probe từng file; không demuxer `concat`; mỗi công cụ có test playlist/concat giả |
| GPS còn lại sau khi chép luồng (rotate, mute, normalize) | Cao | `MediaJob.MetadataOptions`, chỉ map luồng video và audio đầu; test với video điện thoại giả |
| Tên file có `%` làm image2 ghi sai chỗ | Trung | Ghi ra tên tạm cố định rồi đổi tên; test `50%off` cho mọi công cụ |
| Các nhánh xanh riêng nhưng đỏ khi gộp | Trung | T13 và T14: chạy lần lượt năm project test, không agent nào khác đang build |
| Merge nhiều clip 4K vượt trần 4 GB mỗi tiến trình | Trung | Đo ở T18 trước khi phát hành |
| Trình xem bỏ qua góc xoay mới | Trung | Kiểm bằng mắt trên Windows ở T17 |

## Kiểm

Mỗi task: test của chính nó, build, `dotnet format --verify-no-changes`. Đủ năm project test ở T14. App thật, bộ cài và ba review chỉ làm một lần, trước release (CLAUDE.md, "Process").
