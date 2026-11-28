# Giai đoạn 5: giao thông thật (bản thiết kế)

## Quyết định của Anh NiK (28/11)
- Kẹt xe phạt **cục bộ**: giảm hài lòng và giá đất ở ô cạnh đường kẹt.
- Đi làm xa hoặc đường kẹt → **không lấp được việc** (thiếu người làm, ít thuế).
- Xe buýt: **vé bù một phần phí** (~50–80%), lợi ích chính là giảm kẹt.
- Xe trên màn hình chỉ xuất hiện khi có công trình (đã sửa trước 5a).

## Hiện trạng
- Kẹt xe tính **cho cả mạng đường**: `traffic = min(người đi làm, việc làm) × 100 / sức chứa mạng` (`RefreshTraffic`). Một con số cho cả thành phố liền mạch → không có "điểm nghẽn", người chơi không có gì để sửa ngoài xây thêm đường bất kỳ đâu.
- Hệ quả hiện có khi > 100%: −10 hài lòng, −12 giá đất cho mọi ô của mạng.
- Xe trên màn hình chỉ để nhìn (đi ngẫu nhiên/BFS), không phản ánh luồng thật.
- Sức chứa theo loại đường đã có (4a: đại lộ ×2, một chiều ×1,5).

## Hướng kỹ thuật
**Luồng theo ô đường, lấy mẫu chuyến đi** (rẻ, chạy được trên iPhone 11):
- Mỗi lần tính lại (khi đường/khu thay đổi, hoặc mỗi ~30 lượt): gom nhà và chỗ làm thành **cụm 8×8 ô**; mỗi cụm nhà gửi người đi làm tới các cụm việc gần nhất còn chỗ (theo khoảng cách đi đường). Tìm đường **một lần cho mỗi cụm nguồn** (Dijkstra trên đồ thị ô, trọng số = độ dài × hệ số kẹt), cộng luồng vào từng ô đường trên lộ trình.
- **Kẹt theo ô** = luồng / sức chứa loại đường. 2 vòng lặp (gán → tính kẹt → gán lại) để luồng tự né chỗ kẹt.
- **Thời gian đi làm** trung bình mỗi cụm → nhà quá xa/kẹt (> ngưỡng) không lấp được việc → giảm việc có người làm (đã có cơ chế `EmploymentAt`).
- Phạt hài lòng/giá đất **chỉ ở ô cạnh đường kẹt**, không cả mạng.
- Không lưu vào save (tính lại khi tải).

## Các bước
| Bước | Nội dung | Cỡ | Ai |
|---|---|---|---|
| 5a | Luồng theo ô + kẹt theo ô + thời gian đi làm; phạt cục bộ; lớp phủ **Giao thông** (xanh/vàng/đỏ trên từng ô đường); cân bằng lại kinh tế | L | Claude (mô phỏng) + Codex (lớp phủ) |
| 5b | **Xe buýt**: trạm (1 ô cạnh đường), công cụ vẽ tuyến (chạm các trạm theo thứ tự), xe buýt chạy theo tuyến; người trong bán kính trạm đi buýt → bớt luồng xe; vé + phí mỗi xe; bảng tuyến (số khách, lãi/lỗ) | L | Codex |
| 5c | Xe chở hàng: công nghiệp → thương mại/cảng, cộng luồng xe tải | M | Codex |
| 5d | Tàu điện ngầm: ga + đường hầm (không chiếm mặt đất), sức chở lớn | L | sau |

## Rủi ro
- Hiệu năng: số cụm nguồn × Dijkstra. Giới hạn ~300 cụm nguồn mỗi lần tính, chia nhiều khung hình.
- Cân bằng: kẹt cục bộ có thể làm thành phố cũ đột ngột kém vui → cần đo lại bằng `EconomyReportTests` (kịch bản Đô thị lớn) và chỉnh trước khi phát hành.
- Golden test `UtilityPerfTests` sẽ đổi (kẹt xe tham gia hài lòng) — ghi lại có chú thích.
