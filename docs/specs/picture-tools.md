# Công cụ ảnh và chọn trang PDF (v1.5.0)

Trạng thái: **đã chốt** (2026-12-14). Sáu agent đề xuất độc lập theo sáu góc nhìn (đời sống ở Việt Nam, học sinh và giáo viên, văn phòng, người bán hàng, sản phẩm tương tự, nghĩ ngược); chọn những việc nhiều góc nhìn cùng nêu và làm gọn được.

## Vấn đề

Làm sao để người chụp giấy tờ bằng điện thoại gửi đi được một file sạch, đúng cỡ, mà không phải tải lên một trang web lạ?

## Menu

Menu chính của ảnh đã đủ 16 mục, nên ảnh có mũi tên thứ hai **"Flevert: more picture tools"**, chỉ hiện khi giữ Shift (`MenuCascade.PictureTools`, khóa `shell\Flevert.PictureTools`), cùng cơ chế với PDF và video.

| op-id | Menu | Output |
|---|---|---|
| `image.clean-page` | Clean up page photo | `<tên> (clean).jpg` |
| `image.resize-half` / `-1920` / `-1280` | Resize ▸ Half size · 1920 px (Full HD) · 1280 px (email, web) | `<tên> (resized).<đuôi>` |
| `image.square-white` / `-blur` | Make square ▸ White edges · Blurred edges | `<tên> (square).jpg` |
| `pdf.photo-sheet-2` / `-4` | Photos on one A4 page ▸ 2 per page · 4 per page | `<tên đầu> (A4 sheet).pdf` |
| `pdf.keep-pages` | PDF, "Flevert: more PDF tools": Keep pages… | `<tên> (pages).pdf` |

Ngoài ra ảnh `.jfif` (JPEG mà trình duyệt trên Windows hay lưu) có menu Flevert như `.jpg`.

## Yêu cầu

- **Clean up page photo:** giấy xám, bóng đổ thành nền trắng; chữ đậm, dấu đỏ và mực xanh giữ màu; giữ cỡ và chiều ảnh; bỏ GPS. Vùng tối lớn (ảnh in trên trang) không bị làm trắng.
- **Resize:** số là cạnh dài; không bao giờ phóng to (ảnh đã nhỏ thì bỏ qua và nói rõ).
- **Make square:** không cắt gì; phần thêm là màu trắng hoặc chính ảnh làm mờ. Cạnh vuông là cạnh dài; quá 4096 px thì khung không vượt hai lần số điểm ảnh của ảnh và 20.000 px, ảnh được thu nhỏ cho vừa (ảnh panorama), để không vượt ngân sách bộ nhớ.
- **Photos on one A4 page:** chủ yếu cho hai mặt giấy tờ tùy thân trên một trang; A4 đứng, theo thứ tự file; một ảnh hỏng thì không ghi gì và nêu tên ảnh đó.
- **Keep pages…:** gõ `1-3, 5, 8-`; giữ đúng thứ tự gõ. Chữ gõ được phân tích thành số rồi mới dựng lại tham số cho qpdf, không chuyển nguyên văn.
- Quy tắc chung của core và image vẫn áp dụng: ghi nguyên tử, trần bộ nhớ, không ghi gì khi lỗi.

## Để sau, và vì sao

- **Nén PDF dưới N MB**, **watermark chữ trên ảnh**, **che số giấy tờ và mã QR**: có giá trị, cần nhiều thời gian hơn để làm đúng. Che thông tin mà sót thì hại hơn không có.
- **Slide từ video bài giảng, tách nền, phụ đề tự động:** lớn, chất lượng chưa chắc.
- **Word/Excel/PowerPoint → PDF:** phụ thuộc Office trên máy.
- **Video dọc 9:16, preset Shopee:** mũi tên video đã đủ 16 mục.

## Tiêu chí đạt

1. Mỗi mũi tên ≤ 16 mục; gỡ cài không để lại khóa nào.
2. Trang giả lập có bóng đổ: giấy > 245, chữ < 90, dấu đỏ vẫn đỏ.
3. Cỡ, chiều, vị trí ảnh đúng trong test; không còn GPS trong output.
4. Mọi công cụ: tên có `%`, file hỏng và mẻ nhiều file có test.
