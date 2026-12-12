using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace HalliGalliConsoleClient;

internal static class Program
{
    private const int TcpPort = 7777;
    private const int Login = 1, Welcome = 11, LoginFailed = 13;
    private const int Reveal = 3, TableNotice = 50, CardsDealt = 51, TableState = 52;
    private record Row(int PlayerId, string Nickname, string Face, int Remaining);
    private record Reply(int Type, int UserId, int PlayerId, string? Nickname, string? Message,
                         long MatchId, int PlayerCount, int CardCount, int TurnPlayerId, Row[]? Players);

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

        using var client = new TcpClient();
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
                throw new InvalidDataException("로그인 응답이 올바르지 않습니다.");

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

    // TestClient와 같은 TCP 형식: 4바이트 본문 길이 + UTF-8 JSON.
    private static async Task<Reply> LoginAsync(NetworkStream stream, string nickname, CancellationToken token)
    {
        await SendAsync(stream, new { Type = Login, Nickname = nickname }, token);
        return await ReceiveAsync(stream, token);
    }

    private static async Task SendAsync(NetworkStream stream, object packet, CancellationToken token)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(packet);
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await stream.WriteAsync(header, token);
        await stream.WriteAsync(body, token);
    }

    private static async Task<Reply> ReceiveAsync(NetworkStream stream, CancellationToken token)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        int size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size is <= 0 or > 65535) throw new InvalidDataException("잘못된 패킷 크기입니다.");
        byte[] response = new byte[size];
        await stream.ReadExactlyAsync(response, token);
        return JsonSerializer.Deserialize<Reply>(response)
            ?? throw new InvalidDataException("서버 응답이 비어 있습니다.");
    }

    private static void RenderTable(Reply state, string? nickname)
    {
        if (!Console.IsOutputRedirected) Console.Clear();
        Console.WriteLine($"판 {state.MatchId}  |  나: {nickname}  |  남은 카드: {state.CardCount}장");
        Console.WriteLine();
        foreach (var row in state.Players!)
        {
            bool active = row.PlayerId == state.TurnPlayerId;
            if (active) Console.ForegroundColor = ConsoleColor.Green;
            try
            {
                Console.WriteLine($"{row.Nickname} : {(row.Face.Length == 0 ? "-" : row.Face)}");
            }
            finally
            {
                if (active) Console.ResetColor();
            }
        }
        Console.WriteLine();
        Console.WriteLine(state.TurnPlayerId == 0 ? "모든 카드를 뒤집었습니다." : "초록색으로 표시된 플레이어 차례입니다.");
        Console.WriteLine("R 카드 내기  |  F 종 치기  |  Q 종료");
    }

    private static async Task ReceiveTableAsync(NetworkStream stream, string? nickname, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var packet = await ReceiveAsync(stream, token);
            if (packet.Type == TableNotice) Console.WriteLine(packet.Message);
            if (packet.Type is CardsDealt or TableState && packet.Players != null)
                RenderTable(packet, nickname);
        }
    }
    private static async Task ReadInputAsync(NetworkStream stream, string? nickname)
    {
        using var stop = new CancellationTokenSource();
        var receiving = ReceiveTableAsync(stream, nickname, stop.Token);
        try
        {
            while (!receiving.IsCompleted)
            {
                if (!Console.KeyAvailable)
                {
                    await Task.Delay(15);
                    continue;
                }
                switch (Console.ReadKey(intercept: true).Key)
                {
                    case ConsoleKey.R: await SendAsync(stream, new { Type = Reveal }, stop.Token); break;
                    case ConsoleKey.F: Console.WriteLine("[F] 종 치기 입력"); break;
                    case ConsoleKey.Q: return;
                }
            }
        }
        finally
        {
            stop.Cancel();
            try { await receiving; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }
}
