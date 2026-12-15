using System;

using System.IO;

using System.Linq;

using System.Threading.Channels;

using System.Threading.Tasks;

using MongoDB.Bson;

using MongoDB.Bson.IO;

using MongoDB.Bson.Serialization;

namespace HalliGalliServer;

internal sealed record SaveStatus(bool MySql, bool Redis, bool Mongo, bool Backup)
{
    public bool Complete => MySql && Redis && Mongo;
}

internal sealed class SaveQueue
{
    private const int FastAttempts = 5;

    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "pending-matches");

    private readonly Channel<Job> _retries = Channel.CreateUnbounded<Job>(new()
    {
        SingleReader = true
    });

    private sealed class Job(MatchRecord match)
    {
        public MatchRecord Match
        {
            get;
        } = match;

        public string FileName => Path.Combine(Folder, $"{Match.Log.MatchId}-{Match.Log.Id}.json");

        public SaveStatus Status
        {
            get;

            set;
        } = new(false, false, false, false);

        public int Attempts
        {
            get;

            set;
        }
    }

    public event Action<long, SaveStatus>? Updated;

    // 첫 시도는 복구 대기열과 분리해 이전 경기의 장애가 다음 경기를 지연시키지 않게 한다.
    public async Task<SaveStatus> SaveAsync(MatchRecord match)
    {
        match.Log.Id = ObjectId.GenerateNewId();

        var job = new Job(match);

        await AttemptAsync(job);

        return job.Status;
    }

    public async Task RunAsync()
    {
        try
        {
            if (Directory.Exists(Folder))
            {
                foreach (var file in Directory.GetFiles(Folder, "*.json"))
                    Restore(file);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[복구 폴더 오류] {ex.Message}");
        }

        await foreach (var job in _retries.Reader.ReadAllAsync())
        {
            var before = job.Status;

            await AttemptAsync(job);

            if (before != job.Status)
            {
                Updated?.Invoke(job.Match.Log.MatchId, job.Status);
            }
        }
    }

    private void Restore(string file)
    {
        try
        {
            var log = BsonSerializer.Deserialize<MatchLog>(File.ReadAllText(file));

            var winner = log.Players.Single(p => p.Ranking == 1);

            var job = new Job(new MatchRecord(log.MatchId, log, new()
            {
                winner.UserId
            }));

            if (log.Id == ObjectId.Empty || log.MatchId <= 0 || file != job.FileName ||
                log.Players.Count != CardTable.Seats || log.Players.Select(p => p.UserId).Distinct().Count() != CardTable.Seats ||
                log.Events.LastOrDefault()?.Type != "match_finished" || log.Events.Last().UserId != winner.UserId)
            {
                throw new InvalidDataException("경기 정보 불일치");
            }

            job.Status = job.Status with
            {
                Backup = true
            };

            _retries.Writer.TryWrite(job);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[복구 보류] {Path.GetFileName(file)} {ex.GetType().Name}");
        }
    }

    private static void Backup(Job job)
    {
        Directory.CreateDirectory(Folder);

        // BSON의 Int64, UTC 시각과 문서 ID를 JSON 왕복 후에도 보존한다.
        string json = job.Match.Log.ToJson(new JsonWriterSettings
        {
            OutputMode = JsonOutputMode.CanonicalExtendedJson
        });

        string temp = job.FileName + ".tmp";

        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(System.Text.Encoding.UTF8.GetBytes(json));

            stream.Flush(true);
        }
        File.Move(temp, job.FileName);
    }

    private static async Task<bool> TryAsync(Job job, string name, Func<Task> save)
    {
        try
        {
            await save();

            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[저장 실패] 판 {job.Match.Log.MatchId} {name} {job.Attempts}회차 {ex.GetType().Name}");

            return false;
        }
    }

    private async Task AttemptAsync(Job job)
    {
        job.Attempts++;

        var state = job.Status;

        if (state.Backup == false)
        {
            state = state with
            {
                Backup = await TryAsync(job, "JSON", () =>
                {
                    Backup(job);

                    return Task.CompletedTask;
                })
            };
        }

        if (state.MySql == false)
        {
            state = state with
            {
                MySql = await TryAsync(job, "MySQL", () => MatchRepository.SaveAsync(job.Match))
            };
        }

        if (state.MySql && state.Redis == false)
        {
            state = state with
            {
                Redis = await TryAsync(job, "Redis", async () =>
                {
                    if (RedisCache.IsAvailable == false)
                    {
                        throw new InvalidOperationException("Redis 연결 대기");
                    }

                    await RankingCache.RebuildAsync();
                })
            };
        }

        if (state.MySql && state.Mongo == false)
        {
            state = state with
            {
                Mongo = await TryAsync(job, "MongoDB", async () =>
                {
                    if (MongoStore.IsAvailable == false && await MongoStore.ConnectAsync() == false)
                    {
                        throw new InvalidOperationException("MongoDB 연결 대기");
                    }

                    await MatchLogRepository.InsertAsync(job.Match.Log);
                })
            };
        }

        job.Status = state;

        if (state.Complete == false)
        {
            _ = RetryLaterAsync(job);

            return;
        }
        Console.WriteLine($"[저장 완료] 판 {job.Match.Log.MatchId} ({job.Attempts}회차)");

        if (state.Backup == false)
        {
            return;
        }

        try
        {
            File.Delete(job.FileName);

            job.Status = state with
            {
                Backup = false
            };
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[백업 정리 실패] {ex.Message}");
        }
    }

    private async Task RetryLaterAsync(Job job)
    {
        await Task.Delay(TimeSpan.FromSeconds(job.Attempts < FastAttempts ? 2 : 10));

        _retries.Writer.TryWrite(job);
    }
}
