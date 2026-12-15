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

        private static MongoClient? _client;

        private static readonly System.Threading.SemaphoreSlim Connecting = new(1, 1);

        public static async Task<bool> ConnectAsync()
        {
            await Connecting.WaitAsync();

            try
            {
                return IsAvailable || await OpenAsync();
            }
            finally
            {
                Connecting.Release();
            }
        }

        private static async Task<bool> OpenAsync()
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
                var client = _client ??= new MongoClient(config);

                IMongoDatabase db = client.GetDatabase(DB_NAME);

                var sw = System.Diagnostics.Stopwatch.StartNew();

                await db.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1));

                Console.ForegroundColor = ConsoleColor.Green;

                Console.WriteLine($"[Mongo] 연결 성공 — {DB_NAME} ({sw.ElapsedMilliseconds}ms)");

                Console.ResetColor();

                await EnsureIndexesAsync(db.GetCollection<MatchLog>(LOGS_NAME));

                _db = db;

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

                Console.WriteLine("        경기 로그는 로컬에 보관하고 다시 시도합니다.");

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
        private static async Task EnsureIndexesAsync(IMongoCollection<MatchLog> logs)
        {
            var keys = Builders<MatchLog>.IndexKeys;

            await logs.Indexes.CreateManyAsync(new[]
            {
                new CreateIndexModel<MatchLog>(keys.Ascending(x => x.MatchId),
                    new CreateIndexOptions
                    {
                        Unique = true, Name = "uq_match_id"
                    }),
                new CreateIndexModel<MatchLog>(keys.Ascending("players.user_id").Descending(x => x.EndedAt),
                    new CreateIndexOptions
                    {
                        Name = "ix_user_recent"
                    }),
            });
        }
    }
}
