using System.Buffers.Binary;

using System.Net.Sockets;

using System.Text;

using System.Text.Json;

namespace HalliGalliConsoleClient;

internal static class Program
{
    private const int TcpPort = 7777;

    private const int Login = 1, Welcome = 11, LoginFailed = 13;

    private const int Reveal = 3, Bell = 4, TableNotice = 50, CardsDealt = 51, TableState = 52;

    private const int Ready = 5, MatchFinished = 53, ReadyState = 54;

    private const int Ping = 6, Pong = 14;

    private static readonly SemaphoreSlim Sending = new(1, 1);

    private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(15);

    private record ReadyRow(string Nickname, bool Ready);

    private record SaveStatus(bool MySql, bool Redis, bool Mongo, bool Backup);

    private record Leader(int Rank, string Nickname, int Wins);

    private record Result(string Nickname, int Ranking, int FinalCardCount, bool IsWinner, int? Wins, int? GlobalRank);

    private record Row(int PlayerId, string Nickname, string Face, int Remaining, bool Eliminated, bool Left);

    private record Reply(int Type, int UserId, int PlayerId, string? Nickname, string? Message,
                         long MatchId, long BoardVersion, int PlayerCount, int CardCount, int TurnPlayerId, Row[]? Players,
                         string? LastSurvivor, bool Saved, Result[]? Results, ReadyRow[]? ReadyPlayers,
                         Leader[]? TopThree, int TurnSeconds, int AutoStartSeconds, SaveStatus? Storage);

    private static volatile Reply? _displayed;

    public static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        Console.Write("닉네임: ");

        string? nickname = Console.ReadLine()?.Trim();

        if (string.IsNullOrEmpty(nickname))
        {
            Console.WriteLine("닉네임을 입력하세요.");

            return 1;
        }

        using var client = new TcpClient
        {
            NoDelay = true
        };

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            await client.ConnectAsync("127.0.0.1", TcpPort, timeout.Token);

            var stream = client.GetStream();

            Console.WriteLine("서버 연결 완료. 로그인 중...");

            var reply = await LoginAsync(stream, nickname, timeout.Token);

            if (reply.Type == LoginFailed)
            {
                Console.WriteLine($"로그인 실패: {reply.Message}");

                return 1;
            }

            if (reply.Type != Welcome || reply.UserId <= 0 || reply.PlayerId <= 0)
            {
                throw new InvalidDataException("로그인 응답이 올바르지 않습니다.");
            }


            Console.WriteLine($"로그인 성공: {reply.Nickname}");

            Console.WriteLine("R 카드 내기  |  F 종 치기  |  Q 종료");

            await ReadInputAsync(stream, reply.Nickname);

            return 0;
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("서버 연결 또는 로그인 시간이 초과됐습니다.");
        }
        catch (EndOfStreamException)
        {
            Console.WriteLine("서버 연결이 종료됐습니다.");
        }
        catch (Exception ex) when (ex is SocketException or IOException or JsonException or InvalidDataException)
        {
            Console.WriteLine($"통신 오류: {ex.Message}");
        }
        return 1;
    }

    // TCP 형식: 4바이트 본문 길이 + UTF-8 JSON.
    private static async Task<Reply> LoginAsync(NetworkStream stream, string nickname, CancellationToken token)
    {
        await SendAsync(stream, new
        {
            Type = Login, Nickname = nickname
        }, token);

        return await ReceiveAsync(stream, token);
    }

    private static async Task SendAsync(NetworkStream stream, object packet, CancellationToken token)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(packet);

        byte[] frame = new byte[4 + body.Length];

        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);

        body.CopyTo(frame, 4);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);

        timeout.CancelAfter(TimeSpan.FromSeconds(3));

        try
        {
            await Sending.WaitAsync(timeout.Token);

            try
            {
                await stream.WriteAsync(frame, timeout.Token);
            }
            finally
            {
                Sending.Release();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested == false)
        {
            throw new IOException("송신 시간이 3초를 초과했습니다.");
        }
    }

    private static async Task HeartbeatAsync(NetworkStream stream, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));

        while (await timer.WaitForNextTickAsync(token))
        {
            await SendAsync(stream, new
            {
                Type = Ping
            }, token);
        }

    }

    private static async Task<Reply> ReceiveAsync(NetworkStream stream, CancellationToken token)
    {
        byte[] header = new byte[4];

        await stream.ReadExactlyAsync(header, token);

        int size = BinaryPrimitives.ReadInt32LittleEndian(header);

        if (size is <= 0 or > 65535)
        {
            throw new InvalidDataException("잘못된 패킷 크기입니다.");
        }

        byte[] response = new byte[size];

        await stream.ReadExactlyAsync(response, token);

        return JsonSerializer.Deserialize<Reply>(response)
            ?? throw new InvalidDataException("서버 응답이 비어 있습니다.");
    }

    private static void WriteColored(string text, ConsoleColor color)
    {
        Console.ForegroundColor = color;

        try
        {
            Console.Write(text);
        }
        finally
        {
            Console.ResetColor();
        }
    }

    private static void RenderTable(Reply state, string? nickname)
    {
        if (Console.IsOutputRedirected == false)
        {
        }
        Console.WriteLine($"판 {state.MatchId}  |  나: {nickname}  |  남은 카드: {state.CardCount}장");

        if (state.Message != null)
        {
            Console.WriteLine(state.Message);
        }

        Console.WriteLine();

        foreach (var row in state.Players!)
        {
            bool active = row.PlayerId == state.TurnPlayerId;

            if (active)
            {
                WriteColored($"▶ {row.Nickname}", ConsoleColor.Green);
            }
            else
            {
                Console.Write($"  {row.Nickname}");
            }

            Console.Write(" : ");

            if (row.Face.Length == 0)
            {
                Console.Write("-");
            }
            else
            {
                WriteColored(row.Face, row.Face[0] switch
                {
                    '%' => ConsoleColor.Blue,
                    '@' => ConsoleColor.Red,
                    '#' => ConsoleColor.Yellow,
                    '&' => ConsoleColor.Green,
                    _ => ConsoleColor.Gray
                });
            }

            Console.WriteLine(row.Left ? " [퇴장]" : row.Eliminated ? " [탈락]" : "");
        }
        Console.WriteLine();

        Console.WriteLine($"▶ 현재 차례  |  턴당 {state.TurnSeconds}초  |  시간 초과 시 자동 공개");

        Console.WriteLine("R 카드 내기  |  F 종 치기  |  Q 종료");
    }

    private static void RenderResults(Reply packet)
    {
        if (Console.IsOutputRedirected == false)
        {
            Console.Clear();
        }

        Console.WriteLine($"게임 종료 · {packet.MatchId}판 · {packet.LastSurvivor} 승리!");

        Console.WriteLine(packet.Message);

        Console.WriteLine();

        Console.WriteLine("이번 판 순위");

        foreach (var row in packet.Results!)
        {
            string stats = row.Wins.HasValue ? $" · 누적 {row.Wins}승 · 전체 {row.GlobalRank}위" : "";

            if (row.IsWinner)
            {
                Console.ForegroundColor = ConsoleColor.Green;
            }

            Console.WriteLine($"{row.Ranking}위  {row.Nickname} · 카드 {row.FinalCardCount}장{stats}");

            if (row.IsWinner)
            {
                Console.ResetColor();
            }
        }
        if (packet.Storage is
        {
        }
            db)
        {
            string State(bool done) => done ? "완료" : db.MySql ? "실패 (재시도 중)" : "MySQL 저장 대기";

            Console.WriteLine($"[MySQL] 경기 결과 {(db.MySql ? "완료" : "실패 (재시도 중)")}");

            Console.WriteLine($"[Redis] 랭킹 갱신 {State(db.Redis)}");

            Console.WriteLine($"[MongoDB] 경기 로그 {State(db.Mongo)}");

            if (packet.Saved == false)
            {
                Console.WriteLine(db.Backup
                    ? "서버에 JSON 백업을 보관했습니다. 저장을 다시 시도합니다."
                    : "로컬 백업 실패. 서버 종료 시 미저장 기록이 사라질 수 있습니다.");
            }

            if (db.MySql && packet.Results.Any(r => r.Wins.HasValue == false))
            {
                Console.WriteLine("전체 랭킹 조회 실패");
            }
        }
        else
        {
            Console.WriteLine(packet.Saved ? "경기 결과 저장 완료" : "경기 결과 저장 실패");
        }

        if (packet.TopThree is
        {
            Length: > 0
        })
        {
            Console.WriteLine("\n전체 누적 승수 TOP 3");

            foreach (var leader in packet.TopThree)
                Console.WriteLine($"{leader.Rank}위  {leader.Nickname} · {leader.Wins}승");
        }
    }

    private static void RenderReady(Reply packet)
    {
        if (packet.Results != null)
        {
            RenderResults(packet);
        }
        else if (Console.IsOutputRedirected == false)
        {
            Console.Clear();
        }

        var seats = packet.ReadyPlayers!;

        Console.WriteLine($"\n다음 경기 준비 ({seats.Count(p => p.Ready)}/4)");

        foreach (var seat in seats)
        {
            if (seat.Ready)
            {
                Console.ForegroundColor = ConsoleColor.Green;
            }

            Console.WriteLine($"{seat.Nickname}  {(seat.Ready ? "[준비 완료]" : "[대기]")}");

            if (seat.Ready)
            {
                Console.ResetColor();
            }
        }
        if (seats.Length < 4)
        {
            Console.WriteLine($"빈자리 {4 - seats.Length}명");
        }

        if (packet.AutoStartSeconds > 0)
        {
            Console.WriteLine($"3명 준비 후 {packet.AutoStartSeconds}초 뒤 자동 시작 · 전원 준비 시 즉시 시작");
        }

        Console.WriteLine("F 준비  |  Q 종료");
    }

    private static async Task ReceiveTableAsync(NetworkStream stream, string? nickname, CancellationToken token)
    {
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(token);

        watchdog.CancelAfter(HeartbeatTimeout);

        while (token.IsCancellationRequested == false)
        {
            Reply packet;

            try
            {
                packet = await ReceiveAsync(stream, watchdog.Token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw new IOException("15초 동안 서버의 Heartbeat 응답이 없습니다.");
            }
            if (packet.Type == Pong)
            {
                watchdog.CancelAfter(HeartbeatTimeout);

                continue;
            }
            if (packet.Type is MatchFinished or ReadyState && packet.ReadyPlayers != null)
            {
                var previous = _displayed;

                if (packet.Type == ReadyState && previous?.MatchId == packet.MatchId)
                {
                    packet = previous with
                    {
                        ReadyPlayers = packet.ReadyPlayers, AutoStartSeconds = packet.AutoStartSeconds
                    };
                }

                _displayed = packet;

                RenderReady(packet);

                continue;
            }
            if (packet.Type == TableNotice)
            {
                Console.WriteLine(packet.Message);
            }

            if (packet.Type is CardsDealt or TableState && packet.Players != null)
            {
                RenderTable(packet, nickname);

                _displayed = packet;
            }
        }
    }
    private static async Task ReadInputAsync(NetworkStream stream, string? nickname)
    {
        using var stop = new CancellationTokenSource();

        var receiving = ReceiveTableAsync(stream, nickname, stop.Token);

        var heartbeat = HeartbeatAsync(stream, stop.Token);

        try
        {
            while (receiving.IsCompleted == false && heartbeat.IsCompleted == false)
            {
                var key = Task.Run(() => Console.ReadKey(intercept: true).Key);

                if (await Task.WhenAny(receiving, heartbeat, key) != key)
                {
                    break;
                }

                var pressed = await key;

                var state = _displayed;

                if (pressed == ConsoleKey.Q)
                {
                    return;
                }

                if (state?.Type is MatchFinished or ReadyState)
                {
                    if (pressed == ConsoleKey.F)
                    {
                        await SendAsync(stream, new
                        {
                            Type = Ready, state.MatchId
                        }, stop.Token);
                    }

                    continue;
                }
                switch (pressed)
                {
                    case ConsoleKey.R:
                        await SendAsync(stream, new
                        {
                            Type = Reveal, MatchId = state?.MatchId
                        }, stop.Token);

                        break;

                    case ConsoleKey.F:
                        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                        await SendAsync(stream, new
                        {
                            Type = Bell, ClientTimestamp = timestamp,
                            MatchId = state?.MatchId, BoardVersion = state?.BoardVersion
                        }, stop.Token);

                        break;
                }
            }
        }
        finally
        {
            stop.Cancel();

            try
            {
                await Task.WhenAll(receiving, heartbeat);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
            }
        }
    }
}
