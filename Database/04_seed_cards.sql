USE halligalli_game;
START TRANSACTION;
INSERT INTO fruits(fruit_name) VALUES ('%'),('@'),('#'),('&')
ON DUPLICATE KEY UPDATE fruit_name=fruits.fruit_name;

INSERT INTO card_types(fruit_id,fruit_count,copies)
SELECT f.fruit_id,d.n,d.qty
FROM fruits f CROSS JOIN (
    SELECT 1 AS n,5 AS qty UNION ALL SELECT 2,3 UNION ALL SELECT 3,3
    UNION ALL SELECT 4,2 UNION ALL SELECT 5,1
) d
WHERE f.fruit_name IN ('%','@','#','&')
ON DUPLICATE KEY UPDATE copies=d.qty;
COMMIT;

SELECT f.fruit_name, GROUP_CONCAT(c.copies ORDER BY c.fruit_count) AS copies_1_to_5,
       SUM(c.copies) AS total
FROM fruits f JOIN card_types c USING(fruit_id)
GROUP BY f.fruit_id;
