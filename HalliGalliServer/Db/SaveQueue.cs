using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace HalliGalliServer
{
    /// <summary>경기 결과를 순서대로 저장하고 완료 여부를 카드 테이블에 알린다.</summary>
    public class SaveQueue
    {
        /// <summary>실패하면 몇 번까지 다시 시도할지</summary>
        private const int MAX_TRY = 3;

        /// <summary>다시 시도하기 전에 기다리는 시간</summary>
        private const int RETRY_DELAY_MS = 2000;

        private record Request(MatchRecord Match, TaskCompletionSource<bool> Completion);
        private readonly Channel<Request> _channel = Channel.CreateUnbounded<Request>();

        private int _pending;
        private long _saved;
        private long _failed;

        public int  Pending => Volatile.Read(ref _pending);
        public long Saved   => Interlocked.Read(ref _saved);
        public long Failed  => Interlocked.Read(ref _failed);

        /// <summary>
        /// 결과 화면에서 저장 성공 여부를 구분할 수 있도록 작업 완료를 알린다.
        /// </summary>
        public Task<bool> EnqueueAsync(MatchRecord match)
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Increment(ref _pending);
            _channel.Writer.TryWrite(new Request(match, completion));
            return completion.Task;
        }

        /// <summary>작업자 — 서버 시작 때 한 번 띄워 두면 계속 돕니다</summary>
        public async Task RunAsync()
        {
            await foreach (var request in _channel.Reader.ReadAllAsync())
            {
                var m = request.Match;
                bool ok = false;

                for (int attempt = 1; attempt <= MAX_TRY && !ok; attempt++)
                {
                    try
                    {
                        long matchId = await MatchRepository.SaveAsync(m);

                        Console.ForegroundColor = ConsoleColor.Green;
                        Console.WriteLine($"[저장] match_id {matchId} ({m.Log.Players.Count}명)");
                        Console.ResetColor();

                        Interlocked.Increment(ref _saved);
                        ok = true;

                        // MySQL 에 저장된 "뒤에" Redis 랭킹 갱신
                        if (RedisCache.IsAvailable) await RankingCache.EnsureFilledAsync("판 종료");

                        // 판 로그를 MongoDB 에 (matches.match_id 로 두 DB 를 잇습니다)
                        await SaveLogAsync(m, matchId);
                    }
                    catch (Exception ex)
                    {
                        Console.ForegroundColor = ConsoleColor.Yellow;
                        Console.WriteLine($"[저장] {m.RoundNo}판 실패 ({attempt}/{MAX_TRY}) : {ex.Message}");
                        Console.ResetColor();

                        if (attempt < MAX_TRY)
                            await Task.Delay(RETRY_DELAY_MS);
                    }
                }

                if (!ok)
                {
                    Console.ForegroundColor = ConsoleColor.Red;
                    Console.WriteLine($"[저장 실패] {m.RoundNo}판을 끝내 저장하지 못했습니다.");
                    Console.ResetColor();
                    Interlocked.Increment(ref _failed);
                }

                Interlocked.Decrement(ref _pending);
                request.Completion.SetResult(ok);
            }
        }
        private static async Task SaveLogAsync(MatchRecord m, long matchId)
        {
            if (!MongoStore.IsAvailable) return;
            try { await MatchLogRepository.InsertAsync(m.Log); }
            catch (Exception ex) { Console.WriteLine($"[Mongo] 판 {matchId} 저장 실패: {ex.Message}"); }
        }
    }
}
