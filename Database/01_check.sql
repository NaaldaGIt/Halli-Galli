USE halligalli_game;
SHOW TABLES;
SELECT user_id,nickname,created_at FROM players ORDER BY user_id DESC LIMIT 20;
SELECT f.fruit_name,c.fruit_count,c.copies FROM card_types c JOIN fruits f USING(fruit_id);
SELECT p.user_id,p.nickname,SUM(mp.is_winner) AS wins,COUNT(*) AS games
FROM match_players mp JOIN matches m USING(match_id) JOIN players p USING(user_id)
WHERE m.status='finished' GROUP BY p.user_id ORDER BY wins DESC,p.user_id;
