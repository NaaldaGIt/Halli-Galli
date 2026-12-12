-- Run once with the game server stopped. Keep all legacy data in a separate schema.
USE halligalli_game;
CREATE DATABASE IF NOT EXISTS halligalli_score_backup CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
CREATE TABLE new_players (
 user_id INT AUTO_INCREMENT PRIMARY KEY,
 nickname VARCHAR(20) NOT NULL UNIQUE,
 created_at DATETIME(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3)
);
CREATE TABLE new_fruits (
 fruit_id INT AUTO_INCREMENT PRIMARY KEY,
 fruit_name VARCHAR(30) NOT NULL UNIQUE
);
CREATE TABLE new_card_types (
 card_type_id INT AUTO_INCREMENT PRIMARY KEY,
 fruit_id INT NOT NULL,
 fruit_count TINYINT UNSIGNED NOT NULL CHECK (fruit_count >= 1),
 copies SMALLINT UNSIGNED NOT NULL CHECK (copies >= 1),
 UNIQUE (fruit_id, fruit_count),
 FOREIGN KEY (fruit_id) REFERENCES new_fruits(fruit_id)
);
CREATE TABLE new_matches (
 match_id BIGINT AUTO_INCREMENT PRIMARY KEY,
 started_at DATETIME(3) NOT NULL,
 ended_at DATETIME(3) NULL,
 status VARCHAR(12) NOT NULL CHECK (status IN ('playing','finished','aborted'))
);
CREATE TABLE new_match_players (
 match_id BIGINT NOT NULL,
 user_id INT NOT NULL,
 final_card_count INT UNSIGNED NOT NULL,
 ranking INT UNSIGNED NULL CHECK (ranking >= 1),
 is_winner BOOLEAN NOT NULL CHECK (is_winner IN (0,1)),
 PRIMARY KEY (match_id,user_id),
 INDEX ix_user_match (user_id,match_id),
 FOREIGN KEY (match_id) REFERENCES new_matches(match_id),
 FOREIGN KEY (user_id) REFERENCES new_players(user_id)
);
INSERT INTO new_players(user_id,nickname,created_at) SELECT id,nickname,created_at FROM players;
RENAME TABLE match_results TO halligalli_score_backup.match_results,
 matches TO halligalli_score_backup.matches, players TO halligalli_score_backup.players,
 new_players TO players, new_fruits TO fruits, new_card_types TO card_types,
 new_matches TO matches, new_match_players TO match_players;
SHOW TABLES;
