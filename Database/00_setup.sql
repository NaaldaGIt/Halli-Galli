-- 신규 설치용. 기존 점수 기반 DB에는 migrate_score_to_cards.sql을 먼저 실행하세요.
CREATE DATABASE IF NOT EXISTS halligalli_game CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
USE halligalli_game;
CREATE TABLE IF NOT EXISTS players (
 user_id INT AUTO_INCREMENT PRIMARY KEY,
 nickname VARCHAR(20) NOT NULL UNIQUE,
 created_at DATETIME(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3)
);
CREATE TABLE IF NOT EXISTS fruits (
 fruit_id INT AUTO_INCREMENT PRIMARY KEY,
 fruit_name VARCHAR(30) NOT NULL UNIQUE
);
CREATE TABLE IF NOT EXISTS card_types (
 card_type_id INT AUTO_INCREMENT PRIMARY KEY,
 fruit_id INT NOT NULL,
 fruit_count TINYINT UNSIGNED NOT NULL CHECK (fruit_count >= 1),
 copies SMALLINT UNSIGNED NOT NULL CHECK (copies >= 1),
 UNIQUE (fruit_id, fruit_count),
 FOREIGN KEY (fruit_id) REFERENCES fruits(fruit_id)
);
CREATE TABLE IF NOT EXISTS matches (
 match_id BIGINT AUTO_INCREMENT PRIMARY KEY,
 started_at DATETIME(3) NOT NULL,
 ended_at DATETIME(3) NULL,
 status VARCHAR(12) NOT NULL CHECK (status IN ('playing','finished','aborted'))
);
CREATE TABLE IF NOT EXISTS match_players (
 match_id BIGINT NOT NULL,
 user_id INT NOT NULL,
 final_card_count INT UNSIGNED NOT NULL,
 ranking INT UNSIGNED NULL CHECK (ranking >= 1),
 is_winner BOOLEAN NOT NULL CHECK (is_winner IN (0,1)),
 PRIMARY KEY (match_id,user_id),
 INDEX ix_user_match (user_id,match_id),
 FOREIGN KEY (match_id) REFERENCES matches(match_id),
 FOREIGN KEY (user_id) REFERENCES players(user_id)
);
-- 새 계정 생성 시 CHANGE_ME를 로컬 설정과 일치시키세요.
CREATE USER IF NOT EXISTS 'hg_server'@'localhost' IDENTIFIED BY 'CHANGE_ME';
GRANT SELECT, INSERT, UPDATE ON halligalli_game.* TO 'hg_server'@'localhost';
