using System;

using System.Net.Sockets;

using System.Threading;

using System.Threading.Tasks;

using Newtonsoft.Json;

namespace HalliGalliServer
{
    /// <summary>
    /// 클라이언트 한 명과의 연결을 담당
    ///
    /// 클라이언트가 접속할 때마다 이 객체가 하나씩 만들어집니다.
    /// 100명이 접속하면 ClientSession 객체도 100개가 됩니다.
    /// </summary>
    public class ClientSession
    {
        public int    PlayerId
        {
            get;

            private set;
        }
        public string Nickname
        {
            get;

            private set;
        } = "Unknown";

        public int DbPlayerId
        {
            get;

            private set;
        }
        public bool LoggedIn
        {
            get;

            private set;
        }

        /// <summary>닉네임 최대 길이 — players.nickname VARCHAR(20) 과 같아야 합니다</summary>
        public const int MAX_NICKNAME = 20;

        private readonly Socket _socket;

        private int _closed;

        private bool IsConnected => Volatile.Read(ref _closed) == 0;

        private readonly SemaphoreSlim _sending = new(1, 1);

        private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(15);

        private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(3);

        public ClientSession(Socket socket, int playerId)
        {
            _socket   = socket;

            PlayerId  = playerId;
        }

        // ═══════════════════════════════════════
        // 수신 루프 — 클라이언트가 보낸 패킷을 계속 받음
        // ═══════════════════════════════════════
        public async Task RunAsync()
        {
            Console.WriteLine($"[접속] ID:{PlayerId}  {_socket.RemoteEndPoint}");

            using var watchdog = new CancellationTokenSource(HeartbeatTimeout);

            try
            {
                while (IsConnected)
                {
                    // 패킷 하나 받기
                    string? json = await PacketHelper.ReceiveAsync(_socket, watchdog.Token);

                    // null이면 연결이 끊긴 것
                    if (json == null)
                    {
                        break;
                    }

                    if (LoggedIn)
                    {
                        // 게임 큐나 DB 처리를 기다리지 않고 세션에서 직접 응답한다.
                        var header = JsonConvert.DeserializeAnonymousType(json, new
                        {
                            Type = 0
                        });

                        if (header?.Type == PacketType.PING)
                        {
                            watchdog.CancelAfter(HeartbeatTimeout);

                            await SendAsync(new
                            {
                                Type = PacketType.PONG
                            });

                            continue;
                        }
                        GameServer.Instance.Table.Receive(this, json);

                        continue;
                    }

                    // 패킷 처리
                    watchdog.CancelAfter(Timeout.InfiniteTimeSpan);

                    await HandlePacketAsync(json);

                    if (LoggedIn == false)
                    {
                        break;
                    }

                    watchdog.CancelAfter(HeartbeatTimeout);
                }
            }
            catch (OperationCanceledException) when (watchdog.IsCancellationRequested)
            {
                Console.WriteLine($"[시간 초과] ID:{PlayerId} {(LoggedIn ? "Heartbeat" : "로그인")} 15초");
            }
            catch (Exception ex) when (IsConnected == false && ex is SocketException or ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[에러] ID:{PlayerId}  {ex.Message}");
            }
            finally
            {
                Disconnect();
            }
        }

        // ═══════════════════════════════════════
        // 패킷 처리
        // ═══════════════════════════════════════
        private async Task HandlePacketAsync(string json)
        {
            // JSON에서 Type만 먼저 꺼내기
            dynamic? packet = JsonConvert.DeserializeObject(json);

            if (packet == null)
            {
                return;
            }

            int type = (int)packet.Type;

            switch (type)
            {
                case PacketType.LOGIN:
                    await HandleLoginAsync(json);

                    break;

                default:
                    Console.WriteLine($"[경고] 모르는 패킷 타입: {type}");

                    break;
            }
        }

        private async Task RejectAsync(string message)
        {
            await SendAsync(new NoticePacket
            {
                Type = PacketType.LOGIN_FAILED, Message = message
            });

            Disconnect();
        }

        private async Task HandleLoginAsync(string json)
        {
            if (DbPlayerId != 0)
            {
                return;
            }

            string nick = JsonConvert.DeserializeObject<LoginPacket>(json)?.Nickname?.Trim() ?? "";

            if (nick.Length == 0 || nick.Length > MAX_NICKNAME ||
                nick.Contains('|') || nick.Contains(',') || System.Linq.Enumerable.Any(nick, char.IsControl))
            {
                await RejectAsync("닉네임은 쉼표와 | 없이 1~20자로 입력하세요.");

                return;
            }

            PlayerRecord player;

            try
            {
                player = await PlayerRepository.LoginAsync(nick);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DB] 로그인 실패: {ex.GetType().Name}");

                await RejectAsync("DB 연결을 확인하고 다시 접속하세요.");

                return;
            }
            if (GameServer.Instance.TryClaimAccount(player.Id, PlayerId) == false)
            {
                await RejectAsync("이미 접속 중인 계정입니다.");

                return;
            }
            DbPlayerId = player.Id;

            Nickname = player.Nickname;

            string greeting = $"{Nickname}님, 환영합니다. {player.GamesPlayed}판 {player.Wins}승";

            if (player.GamesPlayed > 0 && RedisCache.IsAvailable)
            {
                try
                {
                    var rank = await RankingCache.RankOfAsync(player.Id);

                    if (rank.HasValue)
                    {
                        greeting += $" · 전체 {rank}위";
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Redis] {ex.GetType().Name}");
                }
            }
            await SendAsync(new WelcomePacket
            {
                PlayerId = PlayerId, UserId = player.Id, Nickname = Nickname,
                Wins = player.Wins, Message = greeting
            });

            if (IsConnected == false)
            {
                return;
            }

            LoggedIn = true;

            Console.WriteLine($"[로그인] {Nickname} (user_id {DbPlayerId})");

            GameServer.Instance.Table.Join(this);
        }

        public async Task SendAsync(object packet)
        {
            if (IsConnected == false)
            {
                return;
            }

            using var timeout = new CancellationTokenSource(SendTimeout);

            try
            {
                // PONG과 게임 패킷의 바이트가 섞이지 않도록 대기부터 전체 송신까지 제한한다.
                await _sending.WaitAsync(timeout.Token);

                try
                {
                    if (IsConnected)
                    {
                        await PacketHelper.SendAsync(_socket, packet, timeout.Token);
                    }
                }
                finally
                {
                    _sending.Release();
                }
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                Console.WriteLine($"[시간 초과] ID:{PlayerId} 송신 3초");

                Disconnect();
            }
            catch
            {
                Disconnect();
            }
        }

        // ═══════════════════════════════════════
        // 연결 종료
        // ═══════════════════════════════════════
        public void Disconnect()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0)
            {
                return;
            }

            Console.WriteLine($"[퇴장] {Nickname} (ID:{PlayerId})");

            try
            {
                _socket.Shutdown(SocketShutdown.Both);
            }
            catch
            {
            }
            finally
            {
                _socket.Dispose();
            }

            // 서버에서 제거
            GameServer.Instance.RemoveSession(PlayerId);

            if (DbPlayerId != 0)
            {
                GameServer.Instance.ReleaseAccount(DbPlayerId, PlayerId);
            }

            if (LoggedIn == false)
            {
                return;
            }

            LoggedIn = false;

            GameServer.Instance.Table.Leave(this);
        }
    }
}
