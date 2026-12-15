using System;

using System.IO;

using System.Threading.Tasks;

using MySqlConnector;

using Newtonsoft.Json;

namespace HalliGalliServer
{
    public static class Db
    {
        private const string SETTINGS_FILE = "dbsettings.json";

        /// <summary>dbsettings.json 에서 읽은 연결 문자열</summary>
        public static string ConnectionString
        {
            get;

            private set;
        } = "";

        /// <summary>DB 를 쓸 수 있는 상태인가 (시작할 때 확인)</summary>
        public static bool IsAvailable
        {
            get;

            private set;
        }

        /// <summary>
        /// dbsettings.json 의 Redis 주소
        ///   "127.0.0.1:6379"  — 주소:포트 (Redis 기본 포트 6379)
        /// </summary>
        public static string RedisConfig
        {
            get;

            private set;
        } = "";

        /// <summary>
        /// dbsettings.json 의 MongoDB 주소
        ///   "mongodb://127.0.0.1:27017/?serverSelectionTimeoutMS=3000"
        ///   serverSelectionTimeoutMS : 서버를 못 찾으면 몇 ms 만에 포기할지 (기본 30000 = 30초!)
        /// </summary>
        public static string MongoConfig
        {
            get;

            private set;
        } = "";

        private class Settings
        {
            public string ConnectionString
            {
                get;

                set;
            } = "";

            public string Redis
            {
                get;

                set;
            } = "";

            public string Mongo
            {
                get;

                set;
            } = "";
        }

        /// <summary>설정 파일 읽기</summary>
        public static bool LoadSettings()
        {
            string path = Path.Combine(AppContext.BaseDirectory, SETTINGS_FILE);

            if (File.Exists(path) == false)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;

                Console.WriteLine($"[DB] {SETTINGS_FILE} 가 없습니다.");

                Console.WriteLine("     dbsettings.sample.json 을 복사해서 dbsettings.json 으로 만들고");

                Console.WriteLine("     비밀번호를 적은 뒤 다시 빌드하세요.");

                Console.ResetColor();

                return false;
            }

            Settings? s = JsonConvert.DeserializeObject<Settings>(File.ReadAllText(path));

            ConnectionString = s?.ConnectionString ?? "";

            RedisConfig      = s?.Redis ?? "";

            MongoConfig      = s?.Mongo ?? "";

            return ConnectionString.Length > 0;
        }

        /// <summary>
        /// 연결을 하나 열어서 돌려줍니다
        ///
        /// 받는 쪽은 반드시 await using 으로 받으세요.
        /// </summary>
        public static async Task<MySqlConnection> OpenAsync()
        {
            var conn = new MySqlConnection(ConnectionString);

            await conn.OpenAsync();

            return conn;
        }

        /// <summary>
        /// 서버 시작 때 DB 가 살아 있는지 확인
        ///
        ///     SELECT VERSION();
        /// </summary>
        public static async Task<bool> CheckAsync()
        {
            if (LoadSettings() == false)
            {
                IsAvailable = false;

                return false;
            }

            try
            {
                await using MySqlConnection conn = await OpenAsync();

                await using var cmd = new MySqlCommand("SELECT VERSION()", conn);

                object? version = await cmd.ExecuteScalarAsync();

                Console.ForegroundColor = ConsoleColor.Green;

                Console.WriteLine($"[DB] 연결 성공 — MySQL {version}");

                Console.ResetColor();

                IsAvailable = true;
            }
            catch (MySqlException ex)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;

                Console.WriteLine($"[DB] 연결 실패 ({ex.Number}) {ex.Message}");

                Console.WriteLine(ex.Number switch
                {
                    1045 => "     → 아이디나 비밀번호가 틀렸습니다. dbsettings.json 을 확인하세요.",
                    1049 => "     → DB 가 없습니다. Database/00_setup.sql 을 먼저 실행하세요.",
                    1042 => "     → MySQL에 연결할 수 없습니다. 서비스(MySQL84)와 설정의 주소·포트를 확인하세요.",
                    _    => "     → MySQL 오류 번호와 서버 설정을 확인하세요.",
                });

                Console.WriteLine("     MySQL이 연결될 때까지 로그인이 거부됩니다.");

                Console.ResetColor();

                IsAvailable = false;
            }

            return IsAvailable;
        }
    }
}
