using System;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Driver;

namespace HalliGalliServer
{
    public static class MongoStore
    {
        public const string DB_NAME   = "halligalli";
        public const string LOGS_NAME = "match_logs";

        private static IMongoDatabase? _db;

        public static bool IsAvailable => _db != null;

        /// <summary>판 로그 컬렉션 (MySQL 의 테이블 자리)</summary>
        public static IMongoCollection<MatchLog> Logs => _db!.GetCollection<MatchLog>(LOGS_NAME);

        public static async Task<bool> ConnectAsync()
        {
            string config = Db.MongoConfig;
            if (config.Length == 0)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("[Mongo] dbsettings.json 에 \"Mongo\" 항목이 없습니다. MongoDB 없이 시작합니다.");
                Console.ResetColor();
                return false;
            }

            try
            {
                var client = new MongoClient(config);
                IMongoDatabase db = client.GetDatabase(DB_NAME);

                var sw = System.Diagnostics.Stopwatch.StartNew();
                await db.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1));

                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"[Mongo] 연결 성공 — {DB_NAME} ({sw.ElapsedMilliseconds}ms)");
                Console.ResetColor();

                _db = db;

                // ── 인덱스 만들기 (완성본) ──
                await EnsureIndexesAsync();
                return true;
            }
            catch (NotImplementedException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[Mongo] 연결 실패 — {ex.GetType().Name}");
                Console.WriteLine("        MongoDB 없이 시작합니다. 판 로그는 남지 않습니다. (Windows : 서비스 MongoDB 확인)");
                Console.ResetColor();
                return false;
            }
        }

        /// <summary>
        /// 인덱스 만들기 (완성본) — 이미 있으면 그냥 지나갑니다
        ///
        ///   ① match_id 는 겹치면 안 됨 (unique)  → 같은 판 로그를 두 번 넣으면 11000 에러
        ///   ② players.user_id + ended_at 내림차순 → "홍길동의 최근 판" 을 빨리
        ///
        ///   MySQL 의 CREATE INDEX 와 같은 일입니다. 없으면 컬렉션 전체를 훑습니다(COLLSCAN).
        /// </summary>
        private static async Task EnsureIndexesAsync()
        {
            var keys = Builders<MatchLog>.IndexKeys;
            await Logs.Indexes.CreateManyAsync(new[]
            {
                new CreateIndexModel<MatchLog>(keys.Ascending(x => x.MatchId),
                    new CreateIndexOptions { Unique = true, Name = "uq_match_id" }),
                new CreateIndexModel<MatchLog>(keys.Ascending("players.user_id").Descending(x => x.EndedAt),
                    new CreateIndexOptions { Name = "ix_user_recent" }),
            });
        }
    }
}
