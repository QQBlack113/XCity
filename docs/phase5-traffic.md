# Giai đoạn 5: giao thông thật (bản thiết kế)

## Quyết định của Anh NiK (28/11)
- Kẹt xe phạt **cục bộ**: giảm hài lòng và giá đất ở ô cạnh đường kẹt.
- Đi làm xa hoặc đường kẹt → **không lấp được việc** (thiếu người làm, ít thuế).
- Xe buýt: **vé bù một phần phí** (~50–80%), lợi ích chính là giảm kẹt.
- Xe trên màn hình chỉ xuất hiện khi có công trình (đã sửa trước 5a).

## Hiện trạng trước 5a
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

## Triển khai 5a

- Mỗi cụm dùng điểm đại diện cho các lối vào đường đi được hai chiều với nhau trong cùng ô 8×8. Hai vòng định tuyến dùng cùng đồ thị có hướng. Các nhánh từ điểm đại diện tới lối vào thực tế cũng nhận tải. Giới hạn chuyến đi là chi phí tương đương 120 ô đường trống.
- Tải hiển thị là tỷ lệ giữa số chuyến trong một đợt khởi hành và sức chứa ô đường. Chia số chuyến thành ba đợt để cân bằng. Xanh dưới 70%, vàng từ 70% đến 100%, đỏ trên 100%. Ô cạnh đường đỏ chịu mức phạt −10 hài lòng và −12 giá đất.
- Unity thu thập dữ liệu theo từng khung hình. Từ 48 cụm trở lên, luồng nền định tuyến trên bản sao đồ thị. Kết quả chỉ công bố khi đủ hai vòng. Sửa đường hoặc thay đổi nguồn việc làm hủy phép tính cũ. Nếu tới lượt mô phỏng kế tiếp trong khi đang tính, lượt đó đợi kết quả, còn camera và giao diện vẫn hoạt động. Dữ liệu giao thông được tính lại khi tải save.

Bảng so sánh kết quả `EconomyReportTests` với `main` tại `6896352`, chạy .NET 8 Release với cùng kịch bản và thuế 10%.

| Kịch bản | Dân cuối kỳ | Hài lòng | Tỷ lệ lấp việc | Thuế thương mại + công nghiệp/lượt | Ròng/lượt |
|---|---:|---:|---:|---:|---:|
| Balanced | 180 → 180 | 20 → 13 | 81% → 79% | 153 → 154 | +208 → +189 |
| Metropolis | 20.196 → 16.588 | 77 → 68 | 100% → 86% | 15.672 → 11.547 | +11.830 → +5.636 |
| EarlyServices | 540 → 516 | 44 → 37 | 82% → 76% | 283 → 332 | −16 → −34 |

Balanced và Metropolis vẫn có lãi sau 2.000 lượt. EarlyServices phá sản ở lượt 691, so với 1.214 ở bản gốc. Cần chơi thử kịch bản mở rộng dịch vụ sớm khi kiểm tra cân bằng trên thiết bị.

Trên Windows, ca thử 89.771 ô đã sử dụng mất khoảng 1,49 giây để tính lại toàn bộ. Với ngân sách 4.096 bước mỗi phần, p90 là 0,44 ms và phần chậm nhất là 1,19 ms. Chưa đo trong Unity Player hoặc trên iPhone 11.
