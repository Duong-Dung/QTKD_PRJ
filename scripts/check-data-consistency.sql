-- =============================================================================
-- TASK-113 (PB-39): Kiểm tra tính nhất quán dữ liệu toàn hệ thống QTKD
-- Chạy trong pgAdmin / DBeaver / psql. Kết quả sạch: tất cả violation_count = 0.
-- =============================================================================

-- Bảng tổng hợp kết quả nhanh (4 ràng buộc cốt lõi)
SELECT check_code, check_name, violation_count
FROM (
    -- (1) Không có 2 bảng giá Effective chồng thời gian cùng hợp đồng & nhóm dịch vụ
    SELECT
        'CHECK_01' AS check_code,
        'Bảng giá Effective chồng thời gian cùng hợp đồng/nhóm dịch vụ' AS check_name,
        COUNT(*) AS violation_count
    FROM public.price_lists p1
    JOIN public.price_lists p2
      ON p1.id < p2.id
     AND p1.contract_id = p2.contract_id
     AND lower(p1.service_category) = lower(p2.service_category)
     AND p1.valid_from <= p2.valid_to
     AND p2.valid_from <= p1.valid_to
    WHERE p1.status = 'Effective'
      AND p2.status = 'Effective'

    UNION ALL

    -- (2) Không có 2 kỳ thanh toán chồng thời gian trên cùng hợp đồng
    SELECT
        'CHECK_02' AS check_code,
        'Kỳ thanh toán chồng thời gian trên cùng hợp đồng' AS check_name,
        COUNT(*) AS violation_count
    FROM production.billing_periods b1
    JOIN production.billing_periods b2
      ON b1.id < b2.id
     AND b1.contract_id = b2.contract_id
     AND b1.from_date <= b2.to_date
     AND b2.from_date <= b1.to_date

    UNION ALL

    -- (3) 100% payment_lines đều có snapshot đơn giá không âm
    SELECT
        'CHECK_03' AS check_code,
        'Dòng thanh toán thiếu hoặc có đơn giá snapshot âm' AS check_name,
        COUNT(*) AS violation_count
    FROM payments.payment_lines
    WHERE unit_price IS NULL OR unit_price < 0

    UNION ALL

    -- (4) Không có 2 bảng thanh toán gốc đang hoạt động cho cùng (hợp đồng, kỳ)
    SELECT
        'CHECK_04' AS check_code,
        'Trùng bảng thanh toán gốc hoạt động cho cùng (hợp đồng, kỳ)' AS check_name,
        COUNT(*) AS violation_count
    FROM (
        SELECT contract_id, period_id
        FROM payments.payment_statements
        WHERE is_adjustment = FALSE
          AND status <> 'Cancelled'
        GROUP BY contract_id, period_id
        HAVING COUNT(*) > 1
    ) dup
) summary
ORDER BY check_code;

-- =============================================================================
-- CHI TIẾT VI PHẠM (chỉ trả dòng khi có lỗi)
-- =============================================================================

-- Chi tiết (1): Cặp bảng giá Effective chồng thời gian
SELECT
    'CHECK_01' AS check_code,
    p1.contract_id,
    p1.service_category,
    p1.code AS price_list_1, p1.valid_from AS from_1, p1.valid_to AS to_1,
    p2.code AS price_list_2, p2.valid_from AS from_2, p2.valid_to AS to_2
FROM public.price_lists p1
JOIN public.price_lists p2
  ON p1.id < p2.id
 AND p1.contract_id = p2.contract_id
 AND lower(p1.service_category) = lower(p2.service_category)
 AND p1.valid_from <= p2.valid_to
 AND p2.valid_from <= p1.valid_to
WHERE p1.status = 'Effective'
  AND p2.status = 'Effective';

-- Chi tiết (2): Cặp kỳ thanh toán chồng thời gian
SELECT
    'CHECK_02' AS check_code,
    b1.contract_id,
    b1.period_code AS period_1, b1.from_date AS from_1, b1.to_date AS to_1,
    b2.period_code AS period_2, b2.from_date AS from_2, b2.to_date AS to_2
FROM production.billing_periods b1
JOIN production.billing_periods b2
  ON b1.id < b2.id
 AND b1.contract_id = b2.contract_id
 AND b1.from_date <= b2.to_date
 AND b2.from_date <= b1.to_date;

-- Chi tiết (3): Dòng thanh toán có đơn giá âm / null
SELECT
    'CHECK_03' AS check_code,
    id, statement_id, service_code, service_name, unit_price, quantity, line_total
FROM payments.payment_lines
WHERE unit_price IS NULL OR unit_price < 0;

-- Chi tiết (4): Cặp (hợp đồng, kỳ) có nhiều bảng thanh toán gốc hoạt động
SELECT
    'CHECK_04' AS check_code,
    contract_id,
    period_id,
    COUNT(*) AS active_original_count,
    STRING_AGG(statement_number || ' (' || status || ')', ', ' ORDER BY created_at) AS statements
FROM payments.payment_statements
WHERE is_adjustment = FALSE
  AND status <> 'Cancelled'
GROUP BY contract_id, period_id
HAVING COUNT(*) > 1;
