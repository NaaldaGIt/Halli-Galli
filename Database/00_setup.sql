-- 할리갈리 서버의 현재 코드와 호환되는 초기 DB
-- MySQL root로 실행합니다. 기존 DB, 테이블, 계정을 삭제하지 않습니다.
-- 카드 게임용 테이블 전환은 게임 규칙 구현과 함께 진행합니다.
-- CHANGE_ME 비밀번호를 HalliGalliServer/dbsettings.json과 맞춘 뒤 실행하세요.
CREATE DATABASE IF NOT EXISTS halligalli_game
  CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
USE halligalli_game;
CREATE TABLE IF NOT EXISTS players (
    id INT AUTO_INCREMENT PRIMARY KEY,
    nickname VARCHAR(20) NOT NULL UNIQUE,
    best_score INT NOT NULL DEFAULT 0,
    total_score BIGINT NOT NULL DEFAULT 0,
    games_played INT NOT NULL DEFAULT 0,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    last_login_at DATETIME NULL,
    INDEX idx_best_score (best_score),
    INDEX idx_rank (best_score DESC, id)
);
CREATE TABLE IF NOT EXISTS matches (
    id BIGINT AUTO_INCREMENT PRIMARY KEY,
    started_at DATETIME NOT NULL,
    ended_at DATETIME NULL
);
CREATE TABLE IF NOT EXISTS match_results (
    match_id BIGINT NOT NULL,
    player_id INT NOT NULL,
    score INT NOT NULL,
    ranking INT NOT NULL,
    coins INT NOT NULL DEFAULT 0,
    gems INT NOT NULL DEFAULT 0,
    PRIMARY KEY (match_id, player_id),
    FOREIGN KEY (match_id) REFERENCES matches(id),
    FOREIGN KEY (player_id) REFERENCES players(id)
);
CREATE USER IF NOT EXISTS 'hg_server'@'localhost' IDENTIFIED BY 'CHANGE_ME';
GRANT SELECT, INSERT, UPDATE ON halligalli_game.* TO 'hg_server'@'localhost';
SHOW GRANTS FOR 'hg_server'@'localhost';
SHOW TABLES;
