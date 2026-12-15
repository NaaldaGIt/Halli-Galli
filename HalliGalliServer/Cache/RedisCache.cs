using System;

using System.Threading.Tasks;

using StackExchange.Redis;

namespace HalliGalliServer
{
    public static class RedisCache
    {
        private static ConnectionMultiplexer? _mux;

        /// <summary>Redis 를 쓸 수 있는 상태인가</summary>
        public static bool IsAvailable => _mux != null && _mux.IsConnected;

        /// <summary>명령을 보낼 때 쓰는 창구 (가볍습니다. 필요할 때마다 받아 써도 됩니다)</summary>
        public static IDatabase Db0 => _mux!.GetDatabase();

        /// <summary>끊겼다가 다시 붙었을 때 (Redis 를 재시작한 경우 등)</summary>
        public static event Action? Reconnected;

        public static async Task<bool> ConnectAsync()
        {
            string config = HalliGalliServer.Db.RedisConfig;

            if (config.Length == 0)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;

                Console.WriteLine("[Redis] dbsettings.json 에 \"Redis\" 항목이 없습니다. Redis 없이 시작합니다.");

                Console.ResetColor();

                return false;
            }

            try
            {
                var mux = await ConnectionMultiplexer.ConnectAsync(
                    $"{config},connectTimeout=3000,abortConnect=false");

                if (mux.IsConnected == false)
                {
                    Console.ForegroundColor = ConsoleColor.Yellow;

                    Console.WriteLine($"[Redis] 연결 실패 — {config} 에 Redis 가 켜져 있는지 확인하세요 (Windows : 서비스 Redis).");

                    Console.WriteLine("        Redis 없이 시작합니다. 랭킹은 MySQL 에서 읽습니다.");

                    Console.ResetColor();

                    _mux = mux;    // 뒤에서 계속 다시 붙으려고 하므로 들고 있습니다

                    HookEvents(mux);

                    return false;
                }

                TimeSpan ping = await mux.GetDatabase().PingAsync();

                Console.ForegroundColor = ConsoleColor.Green;

                Console.WriteLine($"[Redis] 연결 성공 — PING {ping.TotalMilliseconds:0.0}ms");

                Console.ResetColor();

                _mux = mux;

                HookEvents(mux);

                return true;
            }
            catch (NotImplementedException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;

                Console.WriteLine($"[Redis] 연결 실패 — {ex.Message}");

                Console.WriteLine("        Redis 없이 시작합니다. 랭킹은 MySQL 에서 읽습니다.");

                Console.ResetColor();

                return false;
            }
        }

        /// <summary>끊김 · 재연결을 로그로 남기고, 재연결되면 알려 줍니다</summary>
        private static void HookEvents(ConnectionMultiplexer mux)
        {
            mux.ConnectionFailed += (_, e) =>
            {
                if (e.ConnectionType != ConnectionType.Interactive)
                {
                    return;
                }

                Console.ForegroundColor = ConsoleColor.Yellow;

                Console.WriteLine($"[Redis] 연결 끊김 ({e.FailureType}) — 랭킹은 MySQL 로 대신합니다.");

                Console.ResetColor();
            };

            mux.ConnectionRestored += (_, e) =>
            {
                if (e.ConnectionType != ConnectionType.Interactive)
                {
                    return;
                }

                Console.ForegroundColor = ConsoleColor.Green;

                Console.WriteLine("[Redis] 다시 연결됨");

                Console.ResetColor();

                Reconnected?.Invoke();
            };
        }
    }
}
