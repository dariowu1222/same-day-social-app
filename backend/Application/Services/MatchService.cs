using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SameDaySocialApp.Domain;
using SameDaySocialApp.Domain.Entities;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using MatchType = SameDaySocialApp.Domain.Enums.MatchType;

namespace SameDaySocialApp.Application.Services;

public sealed class MatchService
{
    /// <summary>一次發幾張卡。左右滑都會消耗候選，5 張配上小規模用戶一天就見底。</summary>
    private const int DeckSize = 10;

    /// <summary>
    /// 左滑的冷卻天數。右滑是永久表態，左滑只是「今天沒興趣」——對方的「今天」
    /// 會變，配對理由也跟著變，所以冷卻期滿就讓他回到牌堆。
    /// 候選池小的時候，這是牌堆唯一的回血來源。
    /// </summary>
    private const int PassCooldownDays = 30;

    /// <summary>
    /// 使用者今天情緒吃力時，牌堆裡保留給「看起來還有餘裕」的人的張數。
    /// 調這個值等於調「同溫層」和「透氣口」的比例，是個產品旋鈕不是實作細節。
    /// </summary>
    private const int SteadySlotsWhenLow = 3;

    /// <summary>
    /// 「最近有來」的兩條線：一週內、一個月內。牌堆先排一週內出現過的人，
    /// 再排一個月內的，最後才是更久沒出現或從來沒有紀錄的人；同一層裡才比分數。
    ///
    /// 為什麼分層而不是加分：右滑一個三個月沒打開 App 的人，結果只有石沉大海，
    /// 契合度再高也一樣。而加分的話，分數夠高的人照樣會壓過真的在線上的人。
    ///
    /// 為什麼不直接濾掉：候選池還小，濾掉等於把牌堆清空。久沒出現的人排在後面補位，
    /// 有人可滑的時候輪不到他們，沒人可滑的時候牌堆也不會是空的。
    ///
    /// 30 天跟左滑冷卻、聊天室閒置到期是同一個長度，三者講的都是「多久算離開」。
    /// </summary>
    private const int FreshDays = 7;
    private const int RecentDays = 30;

    private readonly JsonStorageService storage;
    private readonly AppDbContext? db;
    private readonly NotificationService? notifications;
    private readonly IServiceProvider services;
    private readonly ILogger<MatchService>? logger;

    public MatchService(JsonStorageService storage, IServiceProvider services)
    {
        this.storage = storage;
        this.services = services;
        db = services.GetService<AppDbContext>();
        notifications = services.GetService<NotificationService>();
        logger = services.GetService<ILogger<MatchService>>();
    }

    /// <summary>
    /// 今天的牌堆。這是開 App 之後第一個打的端點。
    ///
    /// 讀資料的方式在 2026-11-25 換過，結果不變。以前是：
    ///   ・整張 users 表原封不動讀進來（每個人的照片網址陣列、自我介紹、所有欄位）
    ///   ・所有不是 PRIVATE 的 today_entries 全部讀進來，再在這裡挑每個人最新的一筆
    ///   ・暫停配對的名單、表態過的名單、封鎖名單各查一次，回來再比對
    /// 使用者愈多、用得愈久，這支就愈慢，而它偏偏是第一眼。
    ///
    /// 現在是：
    ///   ・自己：一列
    ///   ・候選：暫停、已表態、封鎖、（有指定的話）性別在資料庫裡就濾掉，
    ///     而且只拿算分要用的八個欄位（見 CandidateQuery）
    ///   ・今日記錄：資料庫只回每個人最新的那一筆（見 LatestEntriesQuery）
    ///   ・完整的個人資料：只有最後真的要發出去的那幾張才讀
    ///
    /// 算分、排序、偏好的硬界線、帳號狀態的判斷一行都沒動，還是在這裡用同一批函式做。
    /// </summary>
    public List<MatchResponse> GetTodayMatches(string userId)
    {
        return db != null ? TodayMatchesFromDb(db, userId) : TodayMatchesFromFiles(userId);
    }

    private List<MatchResponse> TodayMatchesFromDb(AppDbContext context, string userId)
    {
        var meRecord = context.Users.AsNoTracking().FirstOrDefault(x => x.Id == userId);
        if (meRecord == null)
        {
            return [];
        }

        // 登入者的交友意圖（想認識的對象、年齡範圍）→ 用來篩選候選
        var me = meRecord.ToDomain();

        // 暫停配對：本人暫停則不配對；其他暫停者在 CandidateQuery 裡濾掉
        if (context.UserSettings.AsNoTracking().Any(x => x.UserId == userId && x.PauseMatching))
        {
            return [];
        }

        // 帳號狀態：註銷／封鎖／停權中的人不該出現在任何人的牌堆。
        //
        // 判斷走 AccountStateService（請求閘門用的是同一個），停權到期就回到牌堆：
        // users.status 要等排程把它寫回 ACTIVE 才會變，不能只看那個欄位。
        // 所以這一條留在這裡判斷，不推進 SQL——在查詢裡先用 status = 'ACTIVE' 砍一刀的話，
        // 期滿的人根本到不了這個判斷。
        var now = DateTimeOffset.UtcNow;
        var pool = CandidateQuery(context, userId, WantedGender(me), now.AddDays(-PassCooldownDays))
            .ToList()
            .Where(x => AccountStateService.IsActive(x.AccountStatus, x.SuspendedUntil, now))
            .Select(x => x.ToUser())
            .ToList();

        // 候選池從「使用者」出發，不是從「今日」出發。
        //
        // 先前是拿 today_entries 當池子，等於沒發過今日的人對所有人隱形。
        // 2026-11-03 實測：78 位使用者裡只有 8 位發過今日，其餘 90% 根本不在
        // 任何人的牌堆裡——而且 onboarding 只收個人資料、不會建立今日記錄，
        // 所以一個剛註冊完、資料填得完整的人，什麼都沒做錯就是隱形的，
        // app 裡也沒有任何地方會告訴他。今日有發就當加分素材，沒發也要能被看到。
        //
        // 同一個人同一個時間點有兩筆時資料庫會兩筆都回，所以這裡還是要 MaxBy 收成一筆。
        var latestEntries = LatestEntriesQuery(context)
            .ToList()
            .Select(x => x.ToDomain())
            .GroupBy(x => x.UserId)
            .ToDictionary(g => g.Key, g => g.MaxBy(x => x.CreatedAt)!);

        // 自己的今日同樣可有可無：有就拿來比對事件與情緒，沒有就只比個人資料。
        latestEntries.TryGetValue(userId, out var current);

        // 年齡範圍是硬界線：湊不滿一副牌就發幾張算幾張，不放寬來補。
        // 放寬過的卡片在畫面上和其他人長得一模一樣，使用者只會看到自己
        // 明明設了 25–30 卻跑出 33 歲的人，結論是偏好設定沒有用。
        // BuildDeck 不只是 Take(DeckSize)：使用者今天情緒吃力時會保留幾張
        // 給看起來還有餘裕的人，避免整副牌變成一面負面的鏡子。
        var deck = BuildDeck(RankCandidates(pool, current, latestEntries, me, now), TraitsOf(current, me));
        if (deck.Count == 0) return [];

        // 卡片上要顯示的完整資料（照片、自我介紹、個性……）只為這幾張讀。
        var deckIds = deck.Select(x => x.UserId).ToList();
        var deckUsers = context.Users.AsNoTracking()
            .Where(x => deckIds.Contains(x.Id))
            .ToList()
            .Select(x => x.ToDomain())
            .ToList();

        // 落地只發生在這裡，而且只對真的要發出去的這幾張。
        // 先前是在算分階段對「每一位候選」寫一列，所以 matches 有列不代表
        // 使用者看過那個人——任何靠「列是否存在」判斷已滑過的作法都會失效。
        return ApplyDisplayScore(MaterializeDeck(userId, current, deck, deckUsers));
    }

    /// <summary>
    /// 候選池：除了自己以外，還沒被下面幾條排除的人。
    ///
    ///  ・暫停配對的人
    ///  ・我已經表態過的人：右滑（UserLiked）是永久表態；左滑（PassedAt）只排除冷卻期內——
    ///    對方的「今天」會變，配對理由跟著變，而且候選池小的時候這是唯一的回血來源
    ///  ・封鎖關係的兩個方向：我封鎖的人、以及封鎖我的人
    ///  ・我指定了想認識的性別時，性別不符或沒填的人（跟 MatchesPreferences 同一條規則；
    ///    那邊照樣會再比一次，這裡只是不讓那些列過網路）
    ///
    /// 年齡、地區不在這裡濾：年齡的邊界要照 AgeRules 算、地區要經過 TaiwanAreas 的正規化，
    /// 兩者在 SQL 裡重寫一份就會有兩套規則。帳號狀態也不在這裡濾，理由見呼叫端。
    ///
    /// 只拿算分與篩選用得到的欄位。照片網址陣列、自我介紹那些要等牌堆定了才讀。
    ///
    /// internal static：測試要拿它去確認 Npgsql 翻得出 SQL（記憶體資料庫什麼都翻得過，
    /// 真的資料庫不一定）。
    /// </summary>
    internal static IQueryable<CandidateRow> CandidateQuery(
        AppDbContext context, string userId, string? wantGender, DateTimeOffset passCutoff)
    {
        var query = context.Users.AsNoTracking()
            .Where(u => u.Id != userId)
            .Where(u => !context.UserSettings.Any(s => s.UserId == u.Id && s.PauseMatching))
            .Where(u => !context.Matches.Any(m =>
                m.UserId == userId
                && m.MatchedUserId == u.Id
                && (m.UserLiked || (m.PassedAt != null && m.PassedAt > passCutoff))))
            .Where(u => !context.UserBlocks.Any(b =>
                (b.BlockerId == userId && b.BlockedId == u.Id)
                || (b.BlockedId == userId && b.BlockerId == u.Id)));

        if (wantGender != null)
        {
            query = query.Where(u => u.Gender == wantGender);
        }

        return query.Select(u => new CandidateRow
        {
            Id = u.Id,
            Status = u.Status,
            SuspendedUntil = u.SuspendedUntil,
            Gender = u.Gender,
            Birthday = u.Birthday,
            LocationArea = u.LocationArea,
            InterestTags = u.InterestTags,
            ValueTags = u.ValueTags,
            LastActiveAt = u.LastActiveAt,
        });
    }

    /// <summary>
    /// 每個人最新的一筆非 PRIVATE 今日記錄，由資料庫挑。
    ///
    /// 以前是把所有非 PRIVATE 的今日記錄全部讀回來再挑——一個人每天發一筆，
    /// 用一年就是三百多筆，而要的只有最後那一筆。today_entries 有 (user_id, created_at)
    /// 索引，這句走得到。
    /// </summary>
    internal static IQueryable<TodayEntryRecord> LatestEntriesQuery(AppDbContext context)
    {
        var isPrivate = Visibility.PRIVATE.ToString();
        var visible = context.TodayEntries.AsNoTracking().Where(x => x.Visibility != isPrivate);
        var latestAt = visible
            .GroupBy(x => x.UserId)
            .Select(g => new { UserId = g.Key, At = g.Max(x => x.CreatedAt) });

        return from entry in visible
               join latest in latestAt
                   on new { entry.UserId, At = entry.CreatedAt } equals new { latest.UserId, latest.At }
               select entry;
    }

    /// <summary>候選池查詢回來的一列：算分與篩選要用的欄位，其餘不拿。</summary>
    internal sealed class CandidateRow
    {
        public string Id { get; init; } = "";
        public string Status { get; init; } = "";
        public DateTimeOffset? SuspendedUntil { get; init; }
        public string? Gender { get; init; }
        public DateOnly? Birthday { get; init; }
        public string? LocationArea { get; init; }
        public string[] InterestTags { get; init; } = [];
        public string[] ValueTags { get; init; } = [];
        public DateTimeOffset? LastActiveAt { get; init; }

        /// <summary>
        /// 跟 RecordMapper.ToDomain 同一種解析：不分大小寫，認不得的值當 ACTIVE。
        /// 換讀法不該順便換掉這條規則，所以照抄而不是改用比較嚴的那個多載。
        /// </summary>
        public AccountStatus AccountStatus
            => Enum.TryParse<AccountStatus>(Status, true, out var parsed) ? parsed : AccountStatus.ACTIVE;

        /// <summary>
        /// 包成 User 交給既有的算分函式。沒拿的欄位維持預設值——RankCandidates、
        /// MatchesPreferences、TraitsOf 只讀這裡填的這幾個。
        /// </summary>
        public User ToUser() => new()
        {
            Id = Id,
            Gender = Gender,
            Birthday = Birthday,
            LocationArea = LocationArea,
            InterestTags = InterestTags.ToList(),
            ValueTags = ValueTags.ToList(),
            Status = AccountStatus,
            SuspendedUntil = SuspendedUntil,
            LastActiveAt = LastActiveAt,
        };
    }

    /// <summary>
    /// JSON 儲存模式的牌堆（沒有資料庫時）。整批讀進來再比對，跟資料庫那條在 2026-11-25
    /// 以前的做法一樣——這個模式發不出 token，實際上走不到，留著是為了兩種儲存模式
    /// 的規則不要分岔。
    /// </summary>
    private List<MatchResponse> TodayMatchesFromFiles(string userId)
    {
        var users = LoadUsers();

        var me = users.FirstOrDefault(x => x.Id == userId);
        if (me == null)
        {
            return [];
        }

        var latestEntries = LoadMatchableEntries()
            .GroupBy(x => x.UserId)
            .ToDictionary(g => g.Key, g => g.MaxBy(x => x.CreatedAt)!);

        latestEntries.TryGetValue(userId, out var current);

        var pausedUserIds = LoadPausedUserIds();
        if (pausedUserIds.Contains(userId))
        {
            return [];
        }

        var excluded = LoadExcludedUserIds(userId);
        var now = DateTimeOffset.UtcNow;

        var pool = users
            .Where(x => x.Id != userId
                        && AccountStateService.IsActive(x.Status, x.SuspendedUntil, now)
                        && !pausedUserIds.Contains(x.Id)
                        && !excluded.Contains(x.Id))
            .ToList();

        var deck = BuildDeck(RankCandidates(pool, current, latestEntries, me, now), TraitsOf(current, me));
        return ApplyDisplayScore(MaterializeDeck(userId, current, deck, users));
    }

    // 依登入者交友意圖篩選候選：想認識的對象（性別）+ 年齡範圍 + 地區（見 WithinMyArea）。
    // 都是硬界線，不因為候選不足而放寬——使用者明說不想看的人硬塞進去，
    // 比沒卡可滑更糟。
    //
    // 候選的資料缺漏也擋。先前是「比不出來就放行」，立意是別把真實用戶濾光，
    // 但效果恰好相反：跳過 onboarding、性別與生日都空著的帳號，兩道檢查全繞過去，
    // 照樣發給指定了性別與年齡的人看——資料愈空白愈不受限制，正是上面那條原則
    // 要防的事。改成只要本人表明了偏好、而候選沒有可比對的欄位就不發這張卡；
    // 本人沒表明偏好時一切照舊。候選把 onboarding 補完就自動回到牌堆，
    // 而且對他自己也比較好：空白的卡片被滑到只會先燒掉第一印象。
    private static bool MatchesPreferences(User? me, User? candidate)
    {
        if (me == null || candidate == null) return true;

        var wantGender = WantedGender(me);
        if (wantGender != null)
        {
            if (string.IsNullOrWhiteSpace(candidate.Gender)) return false;
            if (candidate.Gender != wantGender) return false;
        }

        if (me.AgeMin != null || me.AgeMax != null)
        {
            var age = AgeOf(candidate.Birthday);
            if (age == null) return false;
            if (me.AgeMin != null && age < me.AgeMin) return false;
            if (me.AgeMax != null && age > me.AgeMax) return false;
        }

        return WithinMyArea(me, candidate);
    }

    /// <summary>
    /// 我想認識的性別，換成 users.gender 存的值。沒有指定回 null：
    /// "不限"、空值、以及任何對不到男/女的字串都視為沒有指定。
    /// </summary>
    private static string? WantedGender(User me)
        => me.LookingFor switch { "男生" => "男", "女生" => "女", _ => null };

    /// <summary>
    /// 地區偏好：依縣市，或依距離，擇一。
    ///
    /// 這兩個欄位從 onboarding 第一版就讓人填，但一直只有存檔、沒有進配對——
    /// 設了「台北市」照樣滑到高雄。上面那條原則同樣適用：收了偏好卻不照做，
    /// 使用者得到的結論是「偏好設定沒有用」，之後連會生效的那幾項也不信了。
    ///
    /// 依縣市：對方的所在縣市要等於我選的那個。
    /// 依距離：縣市對縣市的直線距離（見 TaiwanAreas，同縣市算 0）要在我設的公里數以內。
    ///
    /// 寫入時兩者已經互斥（ProfileController）；兩個都有值的只剩種子資料，
    /// 以縣市為準——它是明確的選擇，距離則是估算。
    ///
    /// 依距離而我自己沒填所在縣市時不篩：沒有起點就沒有距離可算。這時把所有人
    /// 濾掉等於懲罰一個還沒被問過「你在哪」的人——所在縣市是跟著這次修改才開始收的，
    /// 既有帳號一開始全都是空的。前端會在這個狀態下提示他補上。
    ///
    /// 對方沒填所在縣市則照硬界線的規則擋：我表明了偏好、而對方沒有可比對的欄位。
    /// </summary>
    private static bool WithinMyArea(User me, User candidate)
    {
        var wantArea = TaiwanAreas.Normalize(me.PreferredArea);
        if (wantArea != null)
        {
            return TaiwanAreas.Normalize(candidate.LocationArea) == wantArea;
        }

        if (me.DistanceKm is > 0 && TaiwanAreas.IsKnown(me.LocationArea))
        {
            var km = TaiwanAreas.DistanceKm(me.LocationArea, candidate.LocationArea);
            return km != null && km <= me.DistanceKm;
        }

        return true;
    }

    private static int? AgeOf(DateOnly? birthday) => birthday == null ? null : AgeRules.AgeOf(birthday.Value);

    private HashSet<string> LoadPausedUserIds()
    {
        if (db != null)
        {
            return db.UserSettings.AsNoTracking().Where(s => s.PauseMatching).Select(s => s.UserId).ToHashSet();
        }
        return storage.ReadCollection<UserSettingRecord>("userSettings")
            .Where(s => s.PauseMatching).Select(s => s.UserId).ToHashSet();
    }

    /// <summary>
    /// 右滑（表達同頻）。
    ///
    /// 配對紀錄是依方向各存一列：A 看到 B 是 (A,B)，B 看到 A 是 (B,A)。
    /// 所以「互相喜歡」＝ 自己這列 UserLiked 為 true，且反向那列的 UserLiked
    /// 也是 true。兩邊都成立時才算配對成功，這時才自動開聊天室、才發通知。
    ///
    /// 先前的作法是對方一右滑就立刻通知你，而通知沒有任何去重——100 個人
    /// 右滑就是 100 則一模一樣的「有人對你有共鳴」，而且收到的人也不知道是誰、
    /// 沒有任何可執行的動作。現在只在真的配對成功時通知，數量等於實際配對數。
    /// </summary>
    public LikeOutcome Like(string matchId, string callerId)
    {
        if (db != null)
        {
            var record = db.Matches.FirstOrDefault(x => x.Id == matchId);
            // 所有權驗證：這筆配對必須屬於目前登入者
            if (record == null || record.UserId != callerId)
            {
                return LikeOutcome.NotFound;
            }

            if (!CandidateStillThere(record.MatchedUserId))
            {
                return LikeOutcome.CandidateUnavailable;
            }

            // 同一對人一次只處理一個：兩個人同一瞬間互按時，後到的要看得到先到的那一筆（見 PairGate）
            lock (PairGate(callerId, record.MatchedUserId))
            {
                // 冪等：已經右滑過的就不要再跑一次 CompleteMatch。
                // NotificationService.Add 沒有去重，重跑會讓對方收到第二則一模一樣的
                // 「你們互相同頻了」——正是先前花力氣消掉的通知轟炸。
                // 行動網路下回應掉包、使用者重按，都會走到這裡。
                if (record.UserLiked)
                {
                    var prior = db.Matches.AsNoTracking()
                        .FirstOrDefault(x => x.UserId == record.MatchedUserId && x.MatchedUserId == callerId);
                    return LikeOutcome.Ok(prior is { UserLiked: true }
                        ? CompleteMatch(record.ToDomain(), callerId, record.MatchedUserId, notify: false)
                        : new LikeResult(record.ToDomain(), false, null));
                }

                record.UserLiked = true;

                // 反向那一列：對方看到我的那筆。對方還沒被配到我時不存在，
                // 等他之後滑到我、按了右滑，就會從他那一側觸發同樣的判斷。
                var reciprocal = db.Matches
                    .FirstOrDefault(x => x.UserId == record.MatchedUserId && x.MatchedUserId == callerId);
                var mutual = reciprocal is { UserLiked: true };

                if (mutual)
                {
                    // 兩邊都標記「對方也喜歡我」，各自的卡片才看得出已配對
                    record.MatchedUserLiked = true;
                    reciprocal!.MatchedUserLiked = true;
                }

                db.SaveChanges();

                return LikeOutcome.Ok(mutual
                    ? CompleteMatch(record.ToDomain(), callerId, record.MatchedUserId, notify: true)
                    : new LikeResult(record.ToDomain(), false, null));
            }
        }

        var existing = storage.ReadCollection<MatchRecord>("matches").FirstOrDefault(x => x.Id == matchId);
        if (existing == null || existing.UserId != callerId)
        {
            return LikeOutcome.NotFound;
        }

        if (!CandidateStillThere(existing.MatchedUserId))
        {
            return LikeOutcome.CandidateUnavailable;
        }

        var all = storage.ReadCollection<MatchRecord>("matches");
        var other = all.FirstOrDefault(x => x.UserId == existing.MatchedUserId && x.MatchedUserId == callerId);
        var mutualFile = other is { UserLiked: true };

        if (existing.UserLiked)
        {
            return LikeOutcome.Ok(mutualFile
                ? CompleteMatch(existing, callerId, existing.MatchedUserId, notify: false)
                : new LikeResult(existing, false, null));
        }

        var liked = storage.UpdateOne<MatchRecord>("matches", matchId, match =>
        {
            match.UserLiked = true;
            if (mutualFile) match.MatchedUserLiked = true;
        })!;
        if (mutualFile)
        {
            storage.UpdateOne<MatchRecord>("matches", other!.Id, match => match.MatchedUserLiked = true);
            return LikeOutcome.Ok(CompleteMatch(liked, callerId, existing.MatchedUserId, notify: true));
        }

        return LikeOutcome.Ok(new LikeResult(liked, false, null));
    }

    /// <summary>
    /// 同一對人的同頻，一次只處理一個。
    ///
    /// 「互相同頻」的判斷是：我按下去的時候，對方那一列已經按了。兩個人在同一瞬間
    /// 按下去，兩邊去看對方那一列的時候都還沒存進去，各自存完就都以為只有自己按了——
    /// 沒有配對成功、沒有聊天室、沒有通知。而右滑是永久表態，兩個人從此不會再出現在
    /// 彼此的牌堆，也沒有任何地方會回頭補：互相喜歡的兩個人就這樣永遠配不到。
    /// 排隊之後，後到的那一邊一定看得到先到的那一筆，走的就是平常「一先一後」那條路。
    ///
    /// 鎖在這個行程裡，後端只有一台的時候才算數（多台要改成資料庫層的保證）。
    /// 固定 256 把，不隨配對數長大；不相干的兩對偶爾排到同一把只是多等一下。
    /// 檔案模式只給本機開發用，沒有加。
    /// </summary>
    private static readonly object[] PairGates = Enumerable.Range(0, 256).Select(_ => new object()).ToArray();

    private static object PairGate(string a, string b)
    {
        var key = string.CompareOrdinal(a, b) <= 0 ? $"{a}|{b}" : $"{b}|{a}";
        return PairGates[(uint)key.GetHashCode() % (uint)PairGates.Length];
    }

    /// <summary>
    /// 卡片上這個人現在還在不在。
    ///
    /// 牌是先發後滑的：卡片發到手上之後對方才被封鎖／註銷／停權，右滑仍然走得到
    /// 這裡。先前唯一的防線在 ChatService.CreateRoom，而它丟的例外被 CompleteMatch
    /// 的 catch 吞成一行 log——配對那兩列已經標記成互相、通知也送出去了，使用者
    /// 看到的是「配對成功」加上一間進不去的聊天室，重按幾次結果一模一樣，
    /// 只有伺服器 log 知道發生什麼事。擋在這裡的時候什麼都還沒寫。
    ///
    /// 刻意不把這次右滑記下來：停權的人期滿會回到候選池，到時候這張卡再發一次
    /// 就好；記下來反而等於幫使用者永久排除一個之後會回來的人。
    /// </summary>
    private bool CandidateStillThere(string matchedUserId)
        => AccountStateService.IsActive(db, storage, matchedUserId, DateTimeOffset.UtcNow);

    /// <summary>
    /// 左滑（略過）。
    ///
    /// 記下時間而不是只記一個旗標，是因為左滑只排除冷卻期（PassCooldownDays），
    /// 期滿就讓對方回到牌堆——「今天沒興趣」不等於「永遠沒興趣」，
    /// 而且在候選池還小的時候，這是牌堆唯一的回血來源。
    ///
    /// 重複呼叫是安全的（結果一樣），所以前端可以放心重試。
    ///
    /// 時間一律覆寫，不能因為「已經有值就跳過」。冷卻期滿後對方會回到牌堆，
    /// 這時再左滑一次必須重新計時；若沿用舊時間，他就會每次都立刻再回來，
    /// 使用者滑幾次都趕不走，而 API 每次都回成功。
    /// </summary>
    public bool Pass(string matchId, string callerId)
    {
        if (db != null)
        {
            var record = db.Matches.FirstOrDefault(x => x.Id == matchId);
            if (record == null || record.UserId != callerId)
            {
                return false;
            }

            record.PassedAt = DateTimeOffset.UtcNow;
            db.SaveChanges();
            return true;
        }

        var existing = storage.ReadCollection<MatchRecord>("matches").FirstOrDefault(x => x.Id == matchId);
        if (existing == null || existing.UserId != callerId)
        {
            return false;
        }

        storage.UpdateOne<MatchRecord>("matches", matchId, match => match.PassedAt = DateTimeOffset.UtcNow);
        return true;
    }

    /// <summary>
    /// 配對成功：開聊天室並通知對方。
    ///
    /// 房間用「兩個 userId 排序後串起來」當 sourceId，與誰先按無關，
    /// 所以 ChatService.CreateRoom 的既有去重可以生效——重複呼叫、
    /// 兩邊同時按，都只會得到同一間房。
    /// 通知只發給對方：按下右滑的人自己會在畫面上看到配對成功的提示。
    ///
    /// notify 為 false 代表這是重送（使用者已經右滑過了）：房間照樣查出來給前端，
    /// 但不再發第二則通知。
    /// </summary>
    private LikeResult CompleteMatch(MatchRecord match, string callerId, string otherUserId, bool notify)
    {
        var chat = services.GetService<ChatService>();
        if (chat == null)
        {
            return new LikeResult(match, true, null);
        }

        var pairKey = PairKey(callerId, otherUserId);
        string? roomId = null;
        var limitReached = false;
        try
        {
            roomId = chat.CreateRoom([callerId, otherUserId], "TODAY_MATCH", pairKey).Id;
        }
        catch (ChatPartnerLimitReachedException ex)
        {
            // 額度滿了不是錯誤，是規則。配對本身仍然成立（兩邊都按了右滑是事實），
            // 只是房間要等有人退出才開得起來。這條路要跟下面的「真的出錯」分開，
            // 否則畫面會對使用者說「稍後再試」——他等到天荒地老也不會好。
            limitReached = true;
            logger?.LogInformation(
                "配對成功但聊天對象額度已滿 limit={Limit} full={Full}",
                ex.Limit, string.Join("、", ex.FullUserIds));
        }
        catch (Exception ex)
        {
            // 開房失敗不該讓整個右滑失敗——配對本身已經寫入，
            // 對方之後再按一次或重新進入時會補開。
            // 但一定要記下來：先前這裡是靜默吞掉，結果 source_id 超長被資料庫
            // 擋下時，前端只看到 chatRoomId 是 null，完全查不出原因。
            logger?.LogError(ex, "配對成功但開聊天室失敗 caller={CallerId} other={OtherUserId}", callerId, otherUserId);
        }

        if (notify && !string.IsNullOrWhiteSpace(otherUserId) && otherUserId != callerId)
        {
            notifications?.Add(
                otherUserId,
                "MATCH",
                "你們互相同頻了 ✨",
                "有人和你一樣按下了同頻，開始聊聊吧",
                "chat",
                roomId);

            // 按下同頻的這個人就在畫面前，會直接看到配對成功；另一個人多半不在。
            // 時間取在通知寫入之後：彙總推播靠「通知的時間不晚於這個時間」判斷已經即時推過。
            services.GetService<InstantPushQueue>()?.Matched(otherUserId, roomId, DateTimeOffset.UtcNow);
        }

        return new LikeResult(match, true, roomId, limitReached);
    }

    /// <summary>
    /// 配對雙方的穩定識別碼，當作聊天室的 sourceId。
    ///
    /// 必須與「誰先按」無關，ChatService.CreateRoom 的去重才會生效。
    /// 不能直接把兩個 userId 串起來——chat_rooms.source_id 是 varchar(64)，
    /// 而 userId 本身就有 37 個字元，兩個串起來 75 字元會被資料庫擋下
    /// （第一次就是這樣失敗的，而且當時被 catch 吞掉、查不出原因）。
    /// 改成排序後取 SHA-256 的前 32 個十六進位字元，長度固定 37。
    /// </summary>
    private static string PairKey(string a, string b)
    {
        var ordered = string.Join("|", new[] { a, b }.Order());
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(ordered));
        return "pair_" + Convert.ToHexString(hash)[..32].ToLowerInvariant();
    }

    /// <summary>
    /// 候選池的來源。這裡**不**過濾帳號狀態——過濾在 GetTodayMatches 裡用
    /// AccountStateService.IsActive 做，因為那支會把 suspended_until 一起看進去，
    /// 停權期滿的人即使 status 還停在 SUSPENDED（要等排程寫回）也該回到牌堆。
    /// 在這裡先用 status == ACTIVE 砍一刀的話，期滿的人根本到不了那個判斷。
    /// </summary>
    private List<User> LoadUsers()
    {
        if (db != null)
        {
            return db.Users.AsNoTracking()
                .ToList()
                .Select(x => x.ToDomain())
                .ToList();
        }

        return storage.ReadCollection<User>("users");
    }

    private List<TodayEntry> LoadMatchableEntries()
    {
        if (db != null)
        {
            return db.TodayEntries.AsNoTracking()
                .Where(x => x.Visibility != Visibility.PRIVATE.ToString())
                .ToList()
                .Select(x => x.ToDomain())
                .ToList();
        }

        return storage.ReadCollection<TodayEntry>("todayEntries")
            .Where(x => x.Visibility != Visibility.PRIVATE)
            .ToList();
    }

    /// <summary>
    /// 一位候選的算分結果。純計算、不碰資料庫——排序與 Take 都在這個階段完成，
    /// 只有真的要發出去的那幾張才會落地。
    /// </summary>
    /// <summary>
    /// 一位候選的算分結果。純計算、不碰資料庫——排序與 Take 都在這個階段完成，
    /// 只有真的要發出去的那幾張才會落地。
    /// Entry 可能為 null：沒發過今日的人一樣要能被配到，那時只剩個人資料可比。
    /// </summary>
    private sealed record Candidate(
        string UserId, TodayEntry? Entry, int Score, MatchType Type, List<string> SharedTags)
    {
        /// <summary>多久沒出現：0 一週內、1 一個月內、2 更久或沒有紀錄（見 RecencyTier）。</summary>
        public int Tier { get; init; }

        /// <summary>
        /// 兩則今日都逐字出現的詞（見 SharedWordLexicon）。只影響卡片上的文字，
        /// 不進分數——排序先不動，等看過實際配出來的樣子再決定要不要加權。
        /// </summary>
        public List<string> SharedWords { get; init; } = [];
    }

    /// <summary>
    /// 牌堆的順序：先看多久沒出現，同一層裡才比分數。
    /// RankCandidates 與 BuildDeck 都走這裡，兩邊各寫一份的話遲早會排出不一樣的順序。
    /// </summary>
    private static IOrderedEnumerable<Candidate> InDeckOrder(IEnumerable<Candidate> candidates)
        => candidates.OrderBy(c => c.Tier).ThenByDescending(c => c.Score);

    /// <summary>
    /// 這個人多久沒出現。
    ///
    /// 「出現」取兩個訊號裡比較新的那個：最後活躍時間，以及最新一則今日的時間。
    /// 後者是為了開始記錄活躍時間之前的資料——那時候 last_active_at 全部是空的，
    /// 但有寫今日的人確實來過。兩個都沒有就歸在最後一層，不猜。
    /// </summary>
    private static int RecencyTier(User candidate, TodayEntry? entry, DateTimeOffset now)
    {
        var seenAt = candidate.LastActiveAt;
        if (entry != null && (seenAt == null || entry.CreatedAt > seenAt)) seenAt = entry.CreatedAt;
        if (seenAt == null) return 2;

        var days = (now - seenAt.Value).TotalDays;
        return days <= FreshDays ? 0 : days <= RecentDays ? 1 : 2;
    }

    /// <summary>
    /// 算分素材。興趣與價值觀本來就是長期的，沒發今日就退回個人資料；
    /// 事件、情緒、回應方式講的是「今天」，沒發今日就留空，不拿長期標籤硬湊。
    /// 兩邊欄位對得上，下游就不必為「有沒有今日」分兩套邏輯。
    ///
    /// Response 因此可為 null——「今天想要什麼」只有今日說得準。
    /// </summary>
    private readonly record struct Traits(
        EventType? Event,
        List<string> Emotions,
        List<string> Values,
        List<string> Interests,
        ResponseMode? Response);

    private static Traits TraitsOf(TodayEntry? entry, User? user)
    {
        if (entry != null)
        {
            return new Traits(
                entry.EventType,
                entry.EmotionTags.Select(x => x.ToString()).ToList(),
                entry.ValueTags,
                entry.InterestTags,
                entry.ResponseMode);
        }

        // 事件與情緒講的是「今天發生什麼」，沒填就是沒有，不拿長期標籤硬湊——
        // 湊出來的「你們今天都遇到…」是假的，使用者一眼就看得出來。
        // 興趣與價值觀本來就是長期的，個人資料有就拿來用。
        // Response 給 null，不退回 users.response_preference。那個欄位全站沒有
        // 任何介面可以設定，值一律是註冊時寫死的 JUST_LISTEN——而 JUST_LISTEN
        // 在 ResponseScore 裡是唯一「跟誰都相容」的值。拿它當退路等於讓沒發今日的人
        // 白拿滿分 15 跟「聊天節奏合」標籤，排在真的寫了今日的人前面。
        // 回應方式講的是「我今天想要什麼」，沒發今日就是沒說，不該猜。
        return new Traits(
            null,
            [],
            user?.ValueTags ?? [],
            user?.InterestTags ?? [],
            null);
    }

    /// <summary>吃力的情緒。用來判斷「今天過得不好」，兩個方向都會用到。</summary>
    private static readonly HashSet<string> HeavyEmotions =
    [
        nameof(EmotionTag.TIRED), nameof(EmotionTag.ANGRY), nameof(EmotionTag.SAD),
        nameof(EmotionTag.LONELY), nameof(EmotionTag.ANXIOUS), nameof(EmotionTag.WRONGED),
    ];

    private static bool IsLowMood(IEnumerable<string> emotions) => emotions.Any(HeavyEmotions.Contains);

    /// <summary>
    /// 這個人今天看起來還有餘裕聽別人說話嗎。
    ///
    /// 這是**代理指標**，不是真的知道——資料模型裡沒有任何欄位讓人表示
    /// 「我今天可以聽別人說」（見 WantsSomeoneWithCapacity 的說明）。
    /// 所以只能反過來推：今天有發今日、情緒裡沒有吃力的那幾種、而且自己
    /// 沒有在要安慰或要建議。三個條件都成立才算。
    ///
    /// 沒發今日的人一律不算。不知道就是不知道，寧可保留席空著。
    /// </summary>
    private static bool LooksAvailable(TodayEntry? entry)
    {
        if (entry == null) return false;
        if (WantsSomeoneWithCapacity.Contains(entry.ResponseMode)) return false;
        return !IsLowMood(entry.EmotionTags.Select(x => x.ToString()));
    }

    /// <summary>
    /// 組牌堆。平常就是照順序取前 DeckSize 張（順序見 InDeckOrder：先看多久沒出現，再比分數）。
    ///
    /// 但使用者今天情緒吃力時，保留幾張給「看起來還有餘裕」的人。
    /// 原因是情緒交集每個 +10、回應方式最多 +15，兩個都低落的人會被這兩項
    /// 一起推到最前面，整副牌於是變成一面負面的鏡子。同頻的前提是有人懂，
    /// 不是所有人一起沉下去。
    ///
    /// 刻意不挑「最開心」的人：HAPPY／EXCITED 推給正在低谷的人，常見的反應
    /// 不是被療癒而是「全世界只有我這樣」。這裡要的是平穩、不是高昂。
    ///
    /// 保留席照原本的順序排回去，不固定插在最前面——它是摻進去的，不是推薦。
    /// 湊不到人就讓位，牌堆不會因此變短。
    /// </summary>
    private static List<Candidate> BuildDeck(List<Candidate> ranked, Traits mine)
    {
        if (ranked.Count <= DeckSize || !IsLowMood(mine.Emotions)) return ranked.Take(DeckSize).ToList();

        var reserved = ranked
            .Where(c => LooksAvailable(c.Entry))
            .Take(SteadySlotsWhenLow)
            .Select(c => c.UserId)
            .ToHashSet();

        if (reserved.Count == 0) return ranked.Take(DeckSize).ToList();

        var chosen = ranked.Where(c => reserved.Contains(c.UserId)).ToList();
        foreach (var c in ranked)
        {
            if (chosen.Count >= DeckSize) break;
            if (reserved.Contains(c.UserId)) continue;
            chosen.Add(c);
        }

        return InDeckOrder(chosen).ToList();
    }

    private static List<Candidate> RankCandidates(
        List<User> pool, TodayEntry? current, Dictionary<string, TodayEntry> latestEntries, User? me,
        DateTimeOffset now)
    {
        var mine = TraitsOf(current, me);

        return InDeckOrder(pool
            .Where(candidate => MatchesPreferences(me, candidate))
            .Select(candidate =>
            {
                latestEntries.TryGetValue(candidate.Id, out var entry);
                return ScoreCandidate(mine, candidate, entry) with
                {
                    Tier = RecencyTier(candidate, entry, now),
                    SharedWords = SharedWordLexicon.Find(current?.Content, entry?.Content),
                };
            }))
            .ToList();
    }

    private static Candidate ScoreCandidate(Traits mine, User other, TodayEntry? otherEntry)
    {
        var theirs = TraitsOf(otherEntry, other);
        var sharedTags = new List<string>();
        var score = 0;

        // 兩邊都要有今日才談得上「同一種事件」。少了 null 判斷，
        // 兩個都沒發今日的人會被當成事件相同而加 30 分。
        //
        // RANDOM 也要排除：那是 TodayAnalyzerService 認不出事件類型時的預設值
        // （見 ResolveEventType 最後一行），意思是「不知道發生什麼」，不是
        // 「我們遇到同一件事」。只選心情卡、沒打字的人全都會落在 RANDOM，
        // 算成共同事件的話，空白的今日會因為 +30 排到整副牌最前面。
        if (mine.Event != null && mine.Event != EventType.RANDOM && mine.Event == theirs.Event)
        {
            score += 30;
            sharedTags.Add(mine.Event.Value.ToString());
        }

        var emotionIntersection = mine.Emotions.Intersect(theirs.Emotions).ToList();
        score += emotionIntersection.Count * 10;
        sharedTags.AddRange(emotionIntersection);

        var valueIntersection = mine.Values.Intersect(theirs.Values).ToList();
        score += valueIntersection.Count * 10;
        sharedTags.AddRange(valueIntersection);

        var interestIntersection = mine.Interests.Intersect(theirs.Interests).ToList();
        score += interestIntersection.Count * 5;
        sharedTags.AddRange(interestIntersection);

        var responseScore = ResponseScore(mine.Response, theirs.Response);
        score += responseScore;
        // 標籤只在真的相容時才貼。拿 5 分那種是「兩個人都在要」，
        // 在卡片上寫「聊天節奏合」會是騙人的。
        if (responseScore >= 15)
        {
            sharedTags.Add("RESPONSE_COMPATIBLE");
        }

        var matchType = ResolveMatchType(mine, theirs, emotionIntersection, interestIntersection);
        return new Candidate(other.Id, otherEntry, score, matchType, sharedTags.Distinct().ToList());
    }

    /// <summary>
    /// 把算好分的一副牌落地，並組成前端要的 MatchResponse。
    ///
    /// 回傳的每一個 MatchId 都保證是資料庫裡真實存在的列。這點很重要：
    /// 落地衝突時若把沒寫進去的 Id 當成有效值回傳，使用者後續的 like/pass
    /// 會全部 404，表態靜默遺失、畫面上卻毫無異狀。
    /// </summary>
    private List<MatchResponse> MaterializeDeck(
        string userId, TodayEntry? current, List<Candidate> deck, List<User> users)
    {
        if (deck.Count == 0) return [];

        var ids = PersistDeck(userId, current, deck);

        var responses = new List<MatchResponse>(deck.Count);
        foreach (var candidate in deck)
        {
            // 落地衝突時這副牌可能少幾張。少發幾張卡沒關係，發出死掉的 matchId 才嚴重。
            if (!ids.TryGetValue(candidate.UserId, out var matchId)) continue;

            var user = users.FirstOrDefault(x => x.Id == candidate.UserId);
            responses.Add(new MatchResponse(
                matchId,
                candidate.UserId,
                user?.Nickname ?? "同頻使用者",
                candidate.Score,
                candidate.Type,
                candidate.SharedTags,
                BuildReason(current, candidate.Type, candidate.SharedWords),
                BuildIcebreaker(current, candidate.Type, candidate.SharedWords),
                // 對方有發今日就把內容放上卡片，沒發就留空字串。
                // 卡片其餘欄位（照片、自我介紹、興趣、個性）全部來自個人資料，
                // 所以少了今日不會開天窗，只是少一段當天的話。
                candidate.Entry == null
                    ? string.Empty
                    : SharedWordLexicon.Summarize(candidate.Entry.Content, candidate.SharedWords),
                AgeOf(user?.Birthday),
                user?.LocationArea,
                user?.Bio,
                user?.InterestTags ?? [],
                user?.PhotoDataUrls ?? [],
                // 卡片上顯示的是年齡（上面那一欄）與星座。完整的生日不放進回應。
                user?.Birthday is { } birthday ? AgeRules.ZodiacOf(birthday) : null,
                user?.PersonalityTags ?? [],
                user?.AppearanceTags ?? [],
                user?.Relationship,
                candidate.SharedWords));
        }

        return responses;
    }

    /// <summary>
    /// 把一副牌裡還沒有配對列的對象寫進資料庫，回傳「對象 → matchId」。
    ///
    /// 先前是每位候選各自 SaveChanges（N 次往返）。改成批次之後要注意：
    /// EF 的 SaveChanges 是單一 transaction，只要有一列撞到
    /// ux_matches_user_matched 就整批 rollback，所以結尾一律以資料庫實際的列為準
    /// 重讀一次，不拿記憶體裡那些可能沒落地的 Id。
    /// 同一人同時打兩次 today（StrictMode、冷啟動重試、按「套用並重新配對」）
    /// 會真的撞到。
    /// </summary>
    private Dictionary<string, string> PersistDeck(string userId, TodayEntry? current, List<Candidate> deck)
    {
        var wanted = deck.Select(x => x.UserId).ToList();

        if (db != null)
        {
            // 既有的列連 id 一起拿。以前只拿「有沒有」，寫完再整批重讀一次取 id——
            // 而同一副牌重複打開（回到今日頁、重新整理）是最常見的情況，那時候
            // 一列都不用寫，重讀那一次純粹是多跑一趟。
            var ids = db.Matches.AsNoTracking()
                .Where(x => x.UserId == userId && wanted.Contains(x.MatchedUserId))
                .Select(x => new { x.MatchedUserId, x.Id })
                .ToList()
                .ToDictionary(x => x.MatchedUserId, x => x.Id);

            var added = new List<MatchRecordEntity>();
            foreach (var candidate in deck)
            {
                if (ids.ContainsKey(candidate.UserId)) continue;
                var entity = NewMatch(userId, current, candidate).ToRecord();
                db.Matches.Add(entity);
                added.Add(entity);
            }

            if (added.Count == 0) return ids;

            try
            {
                db.SaveChanges();
                // 整批是同一個 transaction，走到這裡代表每一列都真的寫進去了
                foreach (var entity in added) ids[entity.MatchedUserId] = entity.Id;
                return ids;
            }
            catch (DbUpdateException ex)
            {
                logger?.LogWarning(ex, "配對候選落地衝突，改用資料庫既有列 userId={UserId}", userId);
                foreach (var entity in added)
                {
                    db.Entry(entity).State = EntityState.Detached;
                }
            }

            // 只有撞到才重讀：那一批整個 rollback 了，哪幾列是別的請求寫進去的要問資料庫
            return db.Matches.AsNoTracking()
                .Where(x => x.UserId == userId && wanted.Contains(x.MatchedUserId))
                .ToDictionary(x => x.MatchedUserId, x => x.Id);
        }

        var stored = storage.ReadCollection<MatchRecord>("matches")
            .Where(x => x.UserId == userId && wanted.Contains(x.MatchedUserId))
            .ToDictionary(x => x.MatchedUserId, x => x.Id);

        foreach (var candidate in deck)
        {
            if (stored.ContainsKey(candidate.UserId)) continue;
            var match = NewMatch(userId, current, candidate);
            storage.InsertOne("matches", match);
            stored[candidate.UserId] = match.Id;
        }

        return stored;
    }

    private static MatchRecord NewMatch(string userId, TodayEntry? current, Candidate candidate)
    {
        return new MatchRecord
        {
            Id = $"match_{Guid.NewGuid():N}",
            UserId = userId,
            MatchedUserId = candidate.UserId,
            MatchScore = candidate.Score,
            MatchType = candidate.Type,
            SharedTags = candidate.SharedTags,
            Reason = BuildReason(current, candidate.Type, candidate.SharedWords),
            Icebreaker = BuildIcebreaker(current, candidate.Type, candidate.SharedWords)
        };
    }

    /// <summary>
    /// 候選池要排除的對象：已表態過的人，加上封鎖關係的兩個方向。
    ///
    /// 右滑（UserLiked）是永久表態；左滑（PassedAt）只排除冷卻期內——
    /// 對方的「今天」會變，配對理由跟著變，而且候選池小的時候這是唯一的回血來源。
    /// </summary>
    private HashSet<string> LoadExcludedUserIds(string userId)
    {
        var cutoff = DateTimeOffset.UtcNow.AddDays(-PassCooldownDays);

        if (db != null)
        {
            var decided = db.Matches.AsNoTracking()
                .Where(x => x.UserId == userId && (x.UserLiked || (x.PassedAt != null && x.PassedAt > cutoff)))
                .Select(x => x.MatchedUserId)
                .ToHashSet();

            // 封鎖是雙向遮蔽：我封鎖的人、以及封鎖我的人，都不該再配到。
            decided.UnionWith(db.UserBlocks.AsNoTracking()
                .Where(x => x.BlockerId == userId || x.BlockedId == userId)
                .Select(x => x.BlockerId == userId ? x.BlockedId : x.BlockerId));

            return decided;
        }

        return storage.ReadCollection<MatchRecord>("matches")
            .Where(x => x.UserId == userId && (x.UserLiked || (x.PassedAt != null && x.PassedAt > cutoff)))
            .Select(x => x.MatchedUserId)
            .ToHashSet();
    }

    /// <summary>
    /// 自己也在要東西的那幾種回應方式。
    ///
    /// 先講清楚這組 enum 是什麼，因為名字很容易讀反：五個值**全部**都是
    /// 「我希望對方怎麼對我」，沒有一個表示「我可以給什麼」。
    /// JUST_LISTEN 是「請你只要聽我說、不要急著給建議」（今日頁那張卡寫的是
    /// 「想找人說說／不用急著解決」），不是「我願意聽別人說」。
    /// GIVE_ADVICE 同理，是「給我建議」不是「我能給建議」。
    ///
    /// 所以真正的互補在這份資料上算不出來——沒有供給面。這裡能做的只是
    /// 至少不要把「兩個人都在要」當成最契合。
    /// </summary>
    private static readonly HashSet<ResponseMode> WantsSomeoneWithCapacity =
    [
        ResponseMode.COMFORT_ME,
        ResponseMode.GIVE_ADVICE,
    ];

    /// <summary>
    /// 回應方式的契合分數，滿分 15。
    ///
    /// 原本是個 bool，兩個都選 COMFORT_ME 的人跟「一個想被安慰、一個低需求」
    /// 拿一樣的 15 分。而今日頁最負面的兩張卡（有點累、有點委屈）都對應
    /// COMFORT_ME，所以兩個低落的人會同時吃到情緒交集與這 15 分，雙重加成——
    /// 負面同溫層最強力的那條路徑就在這裡。
    ///
    /// 不給 0 是因為「同病相憐」本身仍然成立，只是不該跟真的接得住的人同分。
    /// </summary>
    private static int ResponseScore(ResponseMode? a, ResponseMode? b)
    {
        // 有一邊今天沒說想要什麼就沒得比。給 0 而不是猜一個值，
        // 否則「沒表態」會變成最好搭配的狀態。
        if (a == null || b == null) return 0;

        if (WantsSomeoneWithCapacity.Contains(a.Value) && WantsSomeoneWithCapacity.Contains(b.Value)) return 5;

        return a == b || a == ResponseMode.JUST_LISTEN || b == ResponseMode.JUST_LISTEN ? 15 : 0;
    }

    /// <summary>給 MatchType 用的門檻。只有拿到滿分才稱得上「回應方式相容」。</summary>
    private static bool IsCompatible(ResponseMode? a, ResponseMode? b) => ResponseScore(a, b) >= 15;

    private static MatchType ResolveMatchType(Traits mine, Traits theirs, List<string> emotions, List<string> interests)
    {
        if (mine.Event != null && mine.Event != EventType.RANDOM && mine.Event == theirs.Event)
        {
            return MatchType.SAME_EVENT;
        }

        if (interests.Count > 0)
        {
            return MatchType.SAME_INTEREST;
        }

        if (IsCompatible(mine.Response, theirs.Response))
        {
            return MatchType.COMPLEMENTARY;
        }

        if (emotions.Count > 0)
        {
            return MatchType.SAME_EMOTION;
        }

        return MatchType.TASK_COMPATIBLE;
    }

    /// <summary>
    /// 事件類型給人看的說法。
    ///
    /// 之前 BuildReason 直接把 enum 名稱內插進中文句子，使用者實際看到的是
    /// 「你們今天都遇到 WORK_STRESS 類型的事情」。對照表漏掉的值就退回代號——
    /// 少一個詞比句子破掉好，而且代號夠醒目，看到就知道該來補。
    /// </summary>
    private static readonly Dictionary<EventType, string> EventLabels = new()
    {
        [EventType.WORK_STRESS] = "工作壓力",
        [EventType.WORK] = "工作",
        [EventType.FAMILY] = "家庭",
        [EventType.FRIENDSHIP] = "朋友",
        [EventType.RELATIONSHIP] = "感情",
        [EventType.STUDY] = "學業",
        [EventType.MONEY] = "金錢",
        [EventType.HEALTH] = "健康",
        [EventType.SMALL_HAPPINESS] = "小確幸",
        [EventType.RANDOM] = "說不上來",
    };

    private static string LabelOf(EventType type) =>
        EventLabels.TryGetValue(type, out var label) ? label : type.ToString();

    // BuildReason／BuildIcebreaker 開成 internal 是為了讓測試能把每一種組合掃過一遍。
    //
    // sharedWords 有東西時優先：兩個人真的都寫到同一個詞，比任何照類型選的句子都具體。
    // 這裡以外的每一句都不能出現「」——前端靠那對括號認出要標記的詞。
    internal static string BuildReason(TodayEntry? current, MatchType type, IReadOnlyList<string>? sharedWords = null)
    {
        if (sharedWords is { Count: > 0 }) return SharedWordLexicon.Reason(sharedWords);

        return type switch
        {
            // SAME_EVENT 只有在雙方都發過今日時才算得出來，所以這裡 current 必定不為 null；
            // 加上判斷是讓編譯器看得懂，不是防真的會發生的情況。
            MatchType.SAME_EVENT when current != null => $"你們今天都遇到{LabelOf(current.EventType)}相關的事情，也都適合從理解開始",
            MatchType.SAME_INTEREST => "你們今天提到相近的興趣，可以從一件小事慢慢聊起",
            MatchType.COMPLEMENTARY => "你們期待的回應方式相容，適合低壓地互相聽聽看",
            MatchType.SAME_EMOTION => "事件不一定相同，但你們今天的情緒很接近",
            // 走到這裡的是 TASK_COMPATIBLE：事件、興趣、回應方式、情緒都沒有對上。
            // 以前這句推薦兩個人「一起完成一個小任務」，但任務功能已經下架，
            // 卡片上寫著一個找不到入口的東西。現在照實說：你們今天不太一樣。
            _ => "你們今天遇到的事不太一樣，也許正好能聽聽不同的一天"
        };
    }

    internal static string BuildIcebreaker(TodayEntry? current, MatchType type, IReadOnlyList<string>? sharedWords = null)
    {
        // 共同的詞有配問題就用它。原本的句子是照事件類型猜的，
        // 會問出兩個人都沒寫到的事（「卻被誤會的感覺嗎」）。
        if (SharedWordLexicon.QuestionFor(sharedWords) is { } question) return question;

        return type switch
        {
            MatchType.SAME_EVENT when current?.EventType == EventType.WORK_STRESS => "你今天也是那種明明很努力，卻被誤會的感覺嗎？",
            // WORK 沒有自己的句子的話會掉到最下面那句通用的開場，
            // 配在「我們今天都在講工作」上太泛了。
            MatchType.SAME_EVENT when current?.EventType == EventType.WORK => "你今天工作上有沒有哪件事，是做完會想跟人說一聲的？",
            MatchType.SAME_EMOTION => "你今天也有那種說不上來，但很想有人懂的感覺嗎？",
            MatchType.SAME_INTEREST => "你今天提到的興趣我也有感，要不要先從一件小事聊起？",
            // 通用的開場。其餘事件類型的 SAME_EVENT、COMPLEMENTARY、TASK_COMPATIBLE 都會用到，
            // 所以不能提任何特定功能——以前這句邀對方「一起完成一個小任務」，任務已經下架。
            _ => "今天有沒有哪件小事，是你想找人說說的？"
        };
    }

    private static List<MatchResponse> ApplyDisplayScore(List<MatchResponse> matches)
    {
        if (matches.Count == 0) return matches;

        var maxScore = matches.Max(x => x.MatchScore);
        var minScore = matches.Min(x => x.MatchScore);
        var range = maxScore == minScore ? 1 : maxScore - minScore;

        return matches.Select(m =>
        {
            var normalized = (double)(m.MatchScore - minScore) / range;
            var display = (int)Math.Round(80 + normalized * 18);
            return m with { MatchScore = display };
        }).ToList();
    }
}

public sealed record MatchResponse(
    string MatchId,
    string MatchedUserId,
    string Nickname,
    int MatchScore,
    MatchType MatchType,
    List<string> SharedTags,
    string Reason,
    string Icebreaker,
    string TodaySummary,
    int? Age = null,
    string? City = null,
    string? Bio = null,
    List<string>? Interests = null,
    List<string>? Photos = null,
    // 星座。這個位置以前是完整的生日（yyyy-MM-dd），讓前端自己算星座；
    // 現在後端算好再給，出生年月日不再跟著每一張卡片送出去。
    string? Zodiac = null,
    // 個性／外貌／感情狀態：使用者在個人檔案填了，但配對卡原本沒帶，
    // 所以別人看到的卡片永遠只有興趣。新參數一律放尾端並給預設值，
    // 既有的具名與位置呼叫都不受影響。
    List<string>? PersonalityTags = null,
    List<string>? AppearanceTags = null,
    string? Relationship = null,
    // 兩則今日都逐字出現的詞。Reason 裡已經用「」寫出來了，這一欄是讓前端
    // 不必去拆句子就知道要標哪幾個詞（理由、對方那段話、破冰問題三個地方都會標）。
    List<string>? SharedWords = null);

/// <summary>
/// 右滑的結果。IsMutual 為 true 時代表兩邊都按了同頻，ChatRoomId 是自動
/// 開好的房間（開房失敗時為 null，前端就只顯示配對成功、不給進聊天的按鈕）。
/// </summary>
/// <summary>
/// ChatRoomId 為 null 時 <see cref="PartnerLimitReached"/> 說明是不是因為額度滿了。
/// 兩者在畫面上要講不一樣的話：額度滿了是「去清理一下」，其他失敗是「等一下再試」。
/// </summary>
public sealed record LikeResult(
    MatchRecord Match, bool IsMutual, string? ChatRoomId, bool PartnerLimitReached = false);

public enum LikeStatus
{
    Ok,
    /// <summary>沒有這筆配對，或它不屬於呼叫者。</summary>
    NotFound,
    /// <summary>卡片上那個人已被封鎖／註銷，或正在停權中。</summary>
    CandidateUnavailable
}

/// <summary>
/// 右滑的結局。
///
/// 先前 Like 只回 LikeResult?：成功，或 null（找不到）。對方中途被處置時落在
/// 「成功」那一側，於是使用者收到的是「配對成功」加上一間進不去的聊天室。
/// 第三種結局要能回到前端，它才有辦法說清楚發生什麼事，也才知道這次右滑
/// 不該排進「下次打開自動補送」的佇列——那是永遠送不出去的。
/// </summary>
public sealed record LikeOutcome(LikeStatus Status, LikeResult? Result)
{
    public static LikeOutcome Ok(LikeResult result) => new(LikeStatus.Ok, result);

    public static LikeOutcome NotFound { get; } = new(LikeStatus.NotFound, null);

    public static LikeOutcome CandidateUnavailable { get; } = new(LikeStatus.CandidateUnavailable, null);
}
