using System;
using System.Net.Sockets;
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
        public int    PlayerId { get; private set; }
        public string Nickname { get; private set; } = "Unknown";

        // ── 5주차 추가 : 위치 정보 ──
        public int X { get; set; }
        public int Y { get; set; }

        /// <summary>
        /// 이 플레이어의 UDP 주소
        ///
        /// TCP 소켓과 UDP 주소는 별개입니다.
        /// 클라이언트가 UDP로 첫 MOVE 패킷을 보내면 그때 채워집니다.
        /// </summary>
        public System.Net.EndPoint? UdpEndPoint { get; set; }

        /// <summary>
        /// 마지막으로 받은 시퀀스 번호
        ///
        /// UDP는 순서를 보장하지 않아서
        /// 이것보다 작은 번호가 오면 오래된 패킷이므로 버립니다.
        /// </summary>
        public int LastSeq { get; set; }

        /// <summary>
        /// 마지막으로 "실제로 반영한" 시퀀스 번호 (6주차 추가)
        ///
        /// LastSeq 와 헷갈리기 쉬운데 역할이 다릅니다.
        ///
        ///   LastSeq   받아본 중 가장 큰 번호   — 중복·역순 패킷을 걸러내는 용도
        ///   AckSeq    걸음에 써먹은 번호       — 클라이언트에게 돌려주는 영수증
        ///
        /// 입력은 줄에 쌓여 있다가 틱마다 하나씩 쓰이므로
        /// 보통 AckSeq 가 LastSeq 보다 몇 개 뒤처져 있습니다.
        ///
        /// 이 값을 STATE 로 보내주면 클라이언트가
        /// "서버는 내 152번까지 처리했다" 를 알고
        /// 그 이후 입력만 다시 적용해 자기 예측을 맞춥니다.
        /// </summary>
        public int AckSeq { get; set; }

        /// <summary>
        /// 다음 걸음이 가능해지는 틱 (6주차 추가)
        ///
        /// 걸음을 옮길 때마다 "지금 틱 + STEP_TICKS" 로 밀어둡니다.
        /// 그 틱이 되기 전에는 입력이 쌓여 있어도 움직이지 않습니다.
        ///
        /// 이 한 줄이 속도핵을 막습니다.
        /// 클라이언트가 초당 300번 보내도 걸음 수는 서버가 셉니다.
        /// </summary>
        public long NextStepTick { get; set; }

        /// <summary>
        /// 모은 아이템 개수 (6주차 추가)
        ///
        /// 이 값도 서버만 바꿉니다.
        /// 클라이언트는 결과를 받아서 보여주기만 합니다.
        /// </summary>
        public int Score { get; set; }

        // ── 8주차 추가 ──

        /// <summary>
        /// DB 의 players.user_id (로그인할 때 채워집니다)
        ///
        /// ★ PlayerId 와 헷갈리지 마세요
        ///
        ///   PlayerId     접속할 때마다 새로 받는 번호   1, 2, 3 ...   (서버를 끄면 사라짐)
        ///   DbPlayerId   DB 에 영원히 남는 번호         홍길동 = 1    (언제 들어와도 같음)
        ///
        /// 판 결과를 저장할 때는 DbPlayerId 를 씁니다.
        /// 로그인하기 전에는 0입니다.
        /// </summary>
        public int DbPlayerId { get; private set; }
        public bool LoggedIn { get; private set; }

        /// <summary>이번 판에 먹은 코인 · 보석 개수</summary>
        public int Coins { get; set; }
        public int Gems  { get; set; }

        /// <summary>닉네임 최대 길이 — players.nickname VARCHAR(20) 과 같아야 합니다</summary>
        public const int MAX_NICKNAME = 20;

        private readonly Socket _socket;
        private bool _isConnected = true;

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

            try
            {
                while (_isConnected)
                {
                    // 패킷 하나 받기
                    string? json = await PacketHelper.ReceiveAsync(_socket);

                    // null이면 연결이 끊긴 것
                    if (json == null) break;

                    Console.WriteLine($"[수신] ID:{PlayerId}  {json}");

                    // 패킷 처리
                    await HandlePacketAsync(json);
                }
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
            if (packet == null) return;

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

        /// <summary>
        /// 로그인 처리
        ///
        /// ── 8주차 : DB 에서 플레이어를 찾거나 만듭니다 ──
        ///
        ///   여기서는 await 로 DB 를 기다려도 됩니다.
        ///   이 함수는 "이 사람 전용" 수신 루프에서 돌기 때문에
        ///   기다리는 동안 멈추는 건 이 사람의 로그인뿐입니다.
        ///   게임 루프(GameLoop)는 계속 돕니다.
        /// </summary>
        private async Task RejectAsync(string message)
        {
            await SendAsync(new NoticePacket { Type = PacketType.LOGIN_FAILED, Message = message });
            Disconnect();
        }

        private async Task HandleLoginAsync(string json)
        {
            if (DbPlayerId != 0) return;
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
            if (!GameServer.Instance.TryClaimAccount(player.Id, PlayerId))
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
                    if (rank.HasValue) greeting += $" · 전체 {rank}위";
                }
                catch (Exception ex) { Console.WriteLine($"[Redis] {ex.GetType().Name}"); }
            }
            await SendAsync(new WelcomePacket
            {
                PlayerId = PlayerId, UserId = player.Id, Nickname = Nickname,
                Wins = player.Wins, Message = greeting
            });
            if (!_isConnected) return;
            LoggedIn = true;
            Console.WriteLine($"[로그인] {Nickname} (user_id {DbPlayerId})");
            await GameServer.Instance.Loop.SendRoundInfoAsync(this);
            GameServer.Instance.Broadcast(new NoticePacket
            {
                Type = PacketType.PLAYER_IN, Message = $"{Nickname}님이 입장했습니다."
            }, exceptPlayerId: PlayerId);
        }

        public async Task SendAsync(object packet)
        {
            if (!_isConnected) return;

            try
            {
                await PacketHelper.SendAsync(_socket, packet);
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
            if (!_isConnected) return;
            _isConnected = false;

            Console.WriteLine($"[퇴장] {Nickname} (ID:{PlayerId})");

            try
            {
                _socket.Shutdown(SocketShutdown.Both);
                _socket.Close();
            }
            catch { }

            // 서버에서 제거
            GameServer.Instance.RemoveSession(PlayerId);
            if (DbPlayerId != 0)
                GameServer.Instance.ReleaseAccount(DbPlayerId, PlayerId);
            if (!LoggedIn) return;
            LoggedIn = false;
            // 다른 사람들에게 퇴장 알림
            GameServer.Instance.Broadcast(new NoticePacket
            {
                Type    = PacketType.PLAYER_OUT,
                Message = $"{Nickname}님이 나갔습니다."
            });
        }
    }
}
