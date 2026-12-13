# 할리갈리 게임 서버

닉네임으로 로그인하면 MySQL에서 계정을 생성하거나 기존 user_id를 반환합니다. 암호 인증은 없습니다. 같은 계정으로 동시에 접속할 수 없습니다.
서로 다른 계정 4명이 로그인하면 서버가 MySQL에서 56장을 읽어 섞고 한 명당 14장씩 나눕니다.
각 기호(`%`, `@`, `#`, `&`)의 과일 수 1~5개에 해당하는 카드는 각각 5, 3, 3, 2, 1장입니다.
카드 순서는 서버에만 보관합니다. 로그인 순서로 차례가 돌아가며 남은 카드가 없는 사람은 건너뜁니다. 추가 접속자는 대기합니다.
경기 중 퇴장하면 해당 참가자만 탈락하고 남은 사람끼리 계속합니다. 퇴장자의 미공개 카드는 이번 판에서 제외하고 마지막 공개 카드는 종 판정에 유지합니다.
새로 접속하거나 재접속한 사람은 진행 중인 판에 합류하지 않습니다. 경기가 끝난 뒤 접속 순으로 빈자리를 채우고 네 명 모두 F로 준비하면 새 판을 시작합니다.

## 실행 및 DB 연결

- 솔루션: `HalliGalli.sln`
- 서버: `HalliGalliServer/HalliGalliServer.csproj`
- Unity 클라이언트: `HalliGalliClient` (Unity 6000.0.23f1)
- MySQL: `127.0.0.1:3307`, DB `halligalli_game`, 계정 `hg_server`
- MongoDB: `127.0.0.1:27017`, DB `halligalli`, 컬렉션 `match_logs`
- Redis: `127.0.0.1:6379`, 랭킹 키 `fruitgame:rank:wins`

MySQL에서 `Database/00_setup.sql`의 `CHANGE_ME`를 실제 비밀번호로 바꿔 실행합니다.
동일한 비밀번호를 `HalliGalliServer/dbsettings.json`에 설정합니다.
이 SQL은 기존 데이터를 삭제하지 않으며, 이미 존재하는 계정의 비밀번호도 변경하지 않습니다.
기존 점수 DB에서 전환할 때는 서버를 중지하고 관리자 계정으로 `Database/migrate_score_to_cards.sql`을 한 번만 실행합니다. 이미 전환한 DB에는 다시 실행하지 않습니다.
기존 테이블은 `halligalli_score_backup`에 보존합니다. 새 테이블은 players, fruits, card_types, matches, match_players입니다.
설치 또는 전환 후 `Database/04_seed_cards.sql`을 실행해 과일 4종과 카드 정의 20개를 등록하세요.
로그인에 MySQL이 필요합니다. TCP 7777로 Type 1과 Nickname을 보내면 성공 시 Type 11, UserId, PlayerId, Nickname, Wins, Message를 받습니다. 실패는 Type 13입니다. Unity에서 실행 인자 `-nick 이름`으로 같은 계정에 다시 접속할 수 있습니다.
Redis는 완료한 판의 누적 승수를 user_id별로 저장하며 서버 시작과 재연결 시 복구합니다. 완료된 판이 없으면 키도 없습니다. Redis는 별도로 실행하세요.
MongoDB의 match_logs에 서버가 match_id와 players.user_id 인덱스를 만듭니다. 새 환경에서는 서버를 한 번 실행한 뒤 W10 폴더에서 mongosh로 아래 명령을 실행해 필드 검증을 적용합니다.

```javascript
db.getSiblingDB("halligalli").runCommand({collMod:"match_logs", validator:JSON.parse(require("fs").readFileSync("Database/match_logs.validator.json","utf8"))})
```

```powershell
dotnet build HalliGalli.sln
dotnet run --project HalliGalliServer
```

콘솔 클라이언트는 서버 실행 후 별도 터미널에서 `dotnet run --project HalliGalliConsoleClient`로 시작합니다.
닉네임을 입력하고 Enter를 누르면 로그인합니다. R은 카드 공개 요청(Type 3)만 보냅니다.
서버가 참가 여부, 차례, 남은 카드를 검사하고 분배 시(Type 51)와 공개 직후(Type 52)에 네 명의 공개 카드와 다음 차례를 동기화합니다.
콘솔은 현재 차례를 초록색으로 표시합니다. Q로 종료합니다.
참가자는 차례와 관계없이 F로 종 판정(Type 4)을 요청할 수 있습니다. 서버는 카드 공개와 같은 큐에서 요청을 순서대로 처리합니다.
F 요청은 MatchId, BoardVersion과 입력 시각(ClientTimestamp, UTC Unix 밀리초)을 포함합니다. 서버는 패킷을 접수할 때 Stopwatch 시각과 순번을 함께 기록하고 접수 순서로 처리합니다. 클라이언트 시각은 기록용입니다.
현재 보이는 카드 중 같은 과일 합계가 정확히 5인 경우, 같은 판과 공개 상태에서 먼저 접수된 유효한 요청 한 건만 성공합니다.
서버는 덮인 카드까지 이번에 뒤집은 카드를 전부 모아 섞고 성공자의 기존 큐 뒤에 넣습니다. 공개 카드를 비운 뒤 획득자와 매수를 전원에게 알립니다.
종을 잘못 치면 다음 좌석부터 다른 생존자에게 한 장씩 보유 카드 큐 앞에서 꺼내 상대 큐 뒤로 보냅니다. 카드가 부족하면 남은 만큼만 지급합니다. 이전 화면에서 보낸 무효 요청에는 벌칙이 없습니다.
카드 공개 또는 벌칙으로 보유 카드가 0장이 되면 즉시 탈락합니다. 탈락자는 R/F를 사용할 수 없고 벌칙 카드도 받지 않습니다. 마지막 공개 카드는 다음 종 성공까지 판정에 포함됩니다.
종 판정 후 기존 차례는 유지하되, 현재 차례인 사람이 탈락하면 다음 생존자에게 넘어갑니다.
카드 공개 또는 벌칙으로 한 명만 남으면 마지막 생존자가 승리합니다. 먼저 탈락한 순서대로 4위, 3위, 2위를 기록합니다.
서버는 MySQL에서 경기 상태와 네 명의 결과를 한 트랜잭션으로 저장하고, 완료된 판의 승수를 집계해 Redis 랭킹을 갱신합니다. MongoDB에는 참가자별 순위와 종료 이벤트를 기록합니다.
경기 결과 저장과 랭킹·로그 처리가 끝나면 결과 패킷(Type 53)으로 이번 판 순위, 남은 카드 수, 누적 승수, 전체 승수 상위 3명과 준비 상태를 전달합니다.
결과 화면에서 F는 재경기 준비(Type 5), Q는 종료입니다. 준비 상태(Type 54)를 네 명에게 공유하며, 같은 사람이 여러 번 눌러도 한 번만 집계합니다.
전원이 준비하면 같은 연결로 새 판을 시작하고 카드를 다시 섞어 14장씩 나눕니다. 준비 중 퇴장하면 빈자리를 채운 사람도 F로 준비해야 합니다.
경기 종료 시 MongoDB match_logs의 events에 판정 결과, 시각, 벌칙 카드 이동, 탈락 및 퇴장을 저장합니다.
기존 수업용 `TestClient`는 그대로 사용할 수 있습니다.

Unity Hub에서 `HalliGalliClient`를 열고 `Assets/Scenes/Main.unity`를 실행합니다.
다른 PC에서는 MySQL 설치 포트에 맞게 설정을 수정합니다. 기말 제출 기본 포트는 3306입니다.
`dbsettings.json`은 비밀번호가 들어 있으므로 Git에 포함하지 않습니다.

## 수업 예제 참고

아래 내용과 02/03 벤치마크 SQL은 전환 전 수업용 예제입니다. 현재 DB에 벤치마크 SQL을 실행하지 마세요. 할리갈리 규칙 구현 완료나 현재 PC의 실행 검증 결과를 뜻하지 않습니다.

### 10주차 실습 자료 (정답 포함)

**TICKET-061 — 판 기록이 남는다**

판 안에서 일어난 일(누가 언제 무엇을 먹었나, 선두가 언제 바뀌었나)을 **MongoDB 판 로그**로 남깁니다.
판 결과(누가 몇 점)의 원본은 MySQL, 판 안의 사건 기록의 원본은 MongoDB, 랭킹은 Redis(빠른 사본).
학생에게는 `W10_Student.zip` 을 배포하세요. 8 · 9주차 부분(MySQL 저장 · Redis 랭킹)은 **완성본**입니다.

---

## 구성

| 폴더 | 내용 | 학생이 고치나 |
|---|---|---|
| `Database/` | 9주차와 같음 (00_setup · 01_check · 02/03 bench) | 실행만 |
| `MongoLab` | **예제 M** — MongoDB 를 C# 으로 9단계 (완성본) | 읽기만 |
| `RedisLab` · `SqlLab` | 9 · 8주차 예제 (복습용) | 읽기만 |
| `HalliGalliServer` | 게임 서버. MongoDB 부분에 TODO 6개 | ★ |
| `TestClient` · `CheatClient` · `HalliGalliClient` | 9주차와 같음 | 실행만 |

---

## 수업 전 준비

1. **MongoDB Community Server 설치** (Windows msi) — <https://www.mongodb.com/try/download/community>
   - 설치 중 "Install MongoD as a Service" 를 켜 두면 Windows 서비스(MongoDB)로 포트 27017 에서 켜져 있습니다.
   - **MongoDB Compass**(GUI)를 같이 설치하면 Workbench 역할 + 화면 아래 mongosh(셸)를 쓸 수 있습니다.
2. MySQL(서비스 MySQL84) · Redis(서비스 Redis) 가 켜져 있는지 확인 — 없어도 서버는 뜹니다
3. `HalliGalliServer/dbsettings.json` 에 `"Mongo": "mongodb://127.0.0.1:27017/?serverSelectionTimeoutMS=3000"` 확인
4. `HalliGalli.sln` → NuGet 복원 (MongoDB.Driver 3.14.1 추가)
5. MongoLab 실행 → 1번에서 `{ "ok" : 1.0 }` 이 나오면 준비 끝

> 확인은 **MongoDB 8.0.23 (리눅스)** + MongoDB.Driver 3.14.1 + mongosh 2.14.3 으로 했습니다. Windows 설치판 · Compass 는 돌려 보지 못했으니 실습실 PC 한 대에서 MongoLab 1~9 를 먼저 돌려 보세요.
> MongoDB 는 SQL 처럼 미리 만들 것이 없습니다. 데이터베이스(halligalli) · 컬렉션(match_logs)은 처음 넣을 때 생기고, 인덱스는 서버가 시작할 때 만듭니다.

---

## TODO 6개와 정답 위치

| # | 파일 | 내용 | MongoDB → C# | 난이도 |
|---|---|---|---|---|
| 1 | `Mongo/MongoStore.cs` | 연결 · ping | `new MongoClient` · `GetDatabase` · `RunCommandAsync(ping)` | ★ |
| 2 | `Mongo/MatchLogRepository.cs` | 판 로그 넣기 | `InsertOneAsync` | ★ |
| 3 | 〃 | 이 닉네임의 최근 판 n개 | `Filter.Eq("players.nickname", …)` · `SortByDescending` · `Limit` | ★★ |
| 4 | 〃 | 판 번호로 찾기 | `Find(x => x.MatchId == id).FirstOrDefaultAsync()` (없으면 null) | ★ |
| 5 | `Db/SaveQueue.cs` | MySQL 저장 뒤 판 로그 저장 | `MatchLog.From(m, matchId)` → TODO 2, 예외는 안에서 | ★★ |
| 6 | `ClientSession.cs` | 로그인 인사에 지난 판 기록 | TODO 3 (n = 1) → 내 기록 찾기 | ★★ |

정답은 이 폴더의 같은 파일, TODO 주석 바로 아래에 있습니다.
학생 버전은 TODO 를 비워 둔 상태로도 빌드 · 실행됩니다. MongoDB 부분이 비어 있으면 판 로그만 남지 않습니다.

| 채운 것 | 서버 로그 |
|---|---|
| 없음 | `[Mongo] TODO 1 이 아직 비어 있습니다. MongoDB 없이 시작합니다.` |
| 1 | `[Mongo] 연결 성공 — halligalli` / 판 끝 `[로그] TODO 5 가 비어 있습니다` |
| 1 · 2 · 5 | 판 끝 `[로그] 1판 → MongoDB (사건 3개 · _id 6b09…)` |
| 1 ~ 5 | 서버 창 `log 홍길동` · `replay 4` |
| 1 ~ 6 | 접속 인사 `… · 전체 2위 · 지난 판 1위 (1점 · 보석 0개)` |

## 서버 콘솔 명령 (추가)

- `log 닉네임` — 그 사람의 최근 판 5개 (MongoDB)
- `replay 판번호` — 그 판에 일어난 일을 시간순으로 (MongoDB). 판번호는 MySQL `matches.id`

---

## 판 로그 문서 (실제 저장된 모양 — mongosh `db.match_logs.findOne()`)

```
{ _id: ObjectId('6b09278ce6357233c8066f62'), match_id: Long('4'), round_no: 1,
  started_at: ISODate('2026-11-27T06:47:32.732Z'), ended_at: ISODate('2026-11-27T06:47:40.771Z'),
  players: [ { db_id: 1, nickname: '홍길동', score: 2, ranking: 1, coins: 2, gems: 0 },
             { db_id: 2, nickname: '김철수', score: 0, ranking: 2, coins: 0, gems: 0 } ],
  events:  [ { t: 7.6, type: 'pickup', who: '홍길동', item: 'coin', points: 1, x: 2, y: 4 },
             { t: 7.6, type: 'lead',   who: '홍길동', score: 1 },
             { t: 7.7, type: 'pickup', who: '홍길동', item: 'coin', points: 1, x: 1, y: 5 } ] }
```

인덱스 : `uq_match_id` (match_id, unique) · `ix_player_recent` (players.nickname, ended_at -1) — "최근 판" 질문이 IXSCAN 으로 도는 것 확인.

---

## 실제로 돌려서 확인한 것

MongoDB 8.0.23 · MongoDB.Driver 3.14.1 · mongosh 2.14.3 + Redis 3.0.7 + MySQL 8.0.46 + .NET 8.

| 확인 | 결과 |
|---|---|
| 서버 시작 | `[Mongo] 연결 성공 — halligalli` · `[Mongo] 판 로그 0개` |
| 봇 2명 × 2판 | 판마다 `[저장]` → `[랭킹]` → `[로그] N판 → MongoDB (사건 N개 · _id …)` |
| `log 홍길동` · `replay 4` | 최근 판 목록 · 사건 시간순 출력 |
| 다시 접속 | `… 전체 2위 · 지난 판 1위 (1점 · 보석 0개)` |
| 게임 중 MongoDB 끄기 → 켜기 | `[로그] MongoDB 저장 실패 (판 결과는 MySQL 에 저장됨) : TimeoutException` (약 3초) → 켜면 다음 판부터 다시 저장 |
| 학생 버전 (TODO 전부 빈 상태) | 빌드 · 실행 · 판 저장 · 랭킹 정상, 판 로그만 없음 |
| MongoLab 1~9 | 전부 실행 (아래 함정들 포함) |

---

## 수업 중 나올 만한 함정

- **serverSelectionTimeoutMS 를 안 붙임** — 기본 30초. MongoDB 가 꺼져 있으면 판 저장 작업자가 판마다 30초씩 기다립니다. (붙이면 3초 — 확인)
- **`new MongoClient` 가 성공했으니 연결된 줄 앎** — 실제 연결은 첫 명령 때. 그래서 TODO 1 에서 ping 을 보냅니다.
- **C# 클래스에 없는 칸이 문서에 있으면 FormatException** — `[BsonIgnoreExtraElements]` (MongoLab 7번, 실제 메시지 : `Element 'x' does not match any field or property of class …`)
- **필터를 문자열로 조립** — `"{ nickname: " + 입력 + " }"` 에 `{ $ne: '' }` → 전원 (MongoLab 8번). Builders / 람다로.
- **"players.nickname" 을 "players.Nickname" 으로 씀** — 문서의 칸 이름(소문자 nickname, `[BsonElement]`)을 써야 합니다. 대소문자 다르면 0개.
- **TODO 5 에서 예외를 밖으로 던짐** — 9주차와 같은 이유. 재시도 루프가 "저장 실패" 로 착각.
- **같은 match_id 를 두 번 넣음** — `MongoWriteException` · DuplicateKey · 11000 (MySQL 1062 자리). 서버는 잡아서 "이미 있습니다" 로 넘어갑니다.
- **시간이 9시간 차이** — MongoDB 는 UTC 로 저장합니다(`ISODate(…Z)`). 화면에 보일 때 `ToLocalTime()`.

---

## 참고 — 검증용 빌드에 대해

자료 제작 환경에서 NuGet 이 막혀 있어 MongoDB.Driver 3.14.1 · MongoDB.Bson · DnsClient 를 GitHub 소스(같은 버전 태그)로 빌드해서 확인했습니다.
압축 기능(zstd · snappy · zlib) 라이브러리 세 개만 빌드용 대체물을 넣었습니다 — 수업 코드는 압축을 켜지 않습니다. 수업 PC 에서는 NuGet 정식 패키지가 복원됩니다.
MongoDB 서버는 conda-forge 의 mongodb 8.0.23 리눅스 빌드, mongosh 는 npm 2.14.3 으로 확인했습니다.
