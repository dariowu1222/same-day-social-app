using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SameDaySocialApp.Domain.Entities;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;

namespace SameDaySocialApp.Application.Services;

/// <summary>
/// 為什麼這個檔案裡的讀取路徑不依帳號狀態過濾（刻意的，不是漏掉）：
///
/// 房間清單、房內訊息、未讀數都是「已經成立的關係」。對方被封鎖或註銷之後把他
/// 從這些地方濾掉，使用者看到的不是「安全了」，而是對話憑空消失、或列表上多出
/// 一間沒有名字沒有頭像的空房——而他前幾天才跟這個人講過話。真正要防的是
/// 「還能被繼續騷擾」，那件事在 Program.cs 的帳號狀態中介軟體就擋住了：
/// 非 ACTIVE 的帳號連請求都發不出來，傳不進任何一間房。
///
/// 所以這裡的分界是：既有的對話留著（CreateRoom 以下的讀取路徑都不擋），
/// 新的關係不再成立（CreateRoom 擋，配對候選池在 MatchService 擋），
/// 對方的完整個人檔案也不再提供（ProfileController 擋）。
/// </summary>
/// <summary>
/// 聊天對象已達上限。帶著上限值與「是誰滿了」——右滑的人需要知道是自己滿了
/// 還是對方滿了，這兩句話要對使用者說得不一樣。
/// </summary>
public sealed class ChatPartnerLimitReachedException(int limit, IReadOnlyList<string> fullUserIds)
    : InvalidOperationException($"聊天對象已達上限 {limit} 人。")
{
    public int Limit { get; } = limit;
    public IReadOnlyList<string> FullUserIds { get; } = fullUserIds;
}

public sealed class ChatService
{
    private readonly JsonStorageService storage;
    private readonly AppDbContext? db;
    private readonly AppSettingsService settings;

    public ChatService(JsonStorageService storage, AppSettingsService settings, IServiceProvider services)
    {
        this.storage = storage;
        this.settings = settings;
        db = services.GetService<AppDbContext>();
    }

    /// <summary>聊天對象上限。走設定服務，後台改完即生效、不必重新部署。</summary>
    private int partnerLimit() => settings.MaxPartners;

    /// <summary>
    /// 這個人目前佔用了幾個聊天對象額度。只算還沒到期的房間——
    /// 跟 CreateRoom 的判斷用同一條規則，兩邊不可以各算各的。
    /// </summary>
    public int CountActivePartners(string userId)
    {
        if (db == null) return 0;
        return db.ChatRoomUsers.AsNoTracking().Count(cru =>
            cru.UserId == userId
            && db.ChatRooms.Any(r => r.Id == cru.ChatRoomId && r.ExpiredAt == null));
    }

    /// <summary>上限值本身，給前端顯示「100 人」用。</summary>
    public int PartnerLimit => partnerLimit();

    /// <summary>
    /// 房間成員檢查：單一 EXISTS 查詢。
    /// 用於各端點的權限守門，取代原本呼叫 GetRoomsByUser（3 次查詢＋組裝整份房間清單），
    /// 每個請求省下 2 次 DB 往返——遠端 DB 下這是聊天延遲的主因之一。
    /// </summary>
    public bool IsRoomMember(string userId, string chatRoomId)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(chatRoomId))
        {
            return false;
        }

        if (db != null)
        {
            return db.ChatRoomUsers.AsNoTracking()
                .Any(x => x.ChatRoomId == chatRoomId && x.UserId == userId);
        }

        return storage.ReadCollection<ChatRoom>("chatRooms")
            .Any(x => x.Id == chatRoomId && x.UserIds.Contains(userId));
    }

    public List<ChatRoom> GetRoomsByUser(string userId)
    {
        if (db != null)
        {
            var roomIds = db.ChatRoomUsers.AsNoTracking()
                .Where(x => x.UserId == userId)
                .Select(x => x.ChatRoomId)
                .ToList();
            var rooms = db.ChatRooms.AsNoTracking()
                .Where(x => roomIds.Contains(x.Id))
                .OrderByDescending(x => x.CreatedAt)
                .ToList();
            var users = db.ChatRoomUsers.AsNoTracking()
                .Where(x => roomIds.Contains(x.ChatRoomId))
                .ToList()
                .GroupBy(x => x.ChatRoomId)
                .ToDictionary(x => x.Key, x => x.AsEnumerable());

            return rooms
                .Select(x => x.ToDomain(
                    users.GetValueOrDefault(x.Id, Array.Empty<ChatRoomUserRecord>())))
                .ToList();
        }

        return storage.ReadCollection<ChatRoom>("chatRooms")
            .Where(x => x.UserIds.Contains(userId))
            .OrderByDescending(x => x.CreatedAt)
            .ToList();
    }

    /// <summary>
    /// 只要房號時走這支。GetRoomsByUser 為了組出完整的 ChatRoom 會再查房間本身
    /// 與所有成員（共 3 句），只為了拿一串 id 的話那兩句是白跑的。
    /// </summary>
    public List<string> GetRoomIdsByUser(string userId)
    {
        if (db == null)
        {
            return GetRoomsByUser(userId).Select(x => x.Id).ToList();
        }

        return db.ChatRoomUsers.AsNoTracking()
            .Where(x => x.UserId == userId)
            .Select(x => x.ChatRoomId)
            .ToList();
    }

    /// <summary>
    /// 檢舉已成立、因此凍結成唯讀的房間。
    ///
    /// 觸發點是「後台審核認定成立」（ReportStatus.RESOLVED），不是「送出檢舉」。
    /// 差別很重要：按送出就凍結的話，任何人都能用一次誤報把對話鎖死，而被檢舉
    /// 的人連申辯的機會都沒有。送出之後到審核之前，兩個人照常聊天。
    /// 審核駁回（DISMISSED）則什麼都不會發生。
    ///
    /// SELF_HARM 不算在內。那個選項在畫面上寫的是「擔心對方想傷害自己」，
    /// 不是舉發違規——按下去的人是在替朋友求救。把他們的對話切斷，等於在
    /// 當事人最需要有人說話的時候把唯一那條線剪掉，而且關心的那一方還會收到
    /// 一則「已對該帳號做出處置」。ApplyAutoModeration 早就把 SELF_HARM 排除在
    /// 自動隱藏之外，理由一樣。
    ///
    /// 檢舉的對象是「人」不是「房間」，所以同一個人的每一間房都會一起凍結——
    /// 不然換一間房又能繼續聊，等於沒有處置。
    ///
    /// 凍結只對檢舉人生效：被檢舉的人照常傳得進來，不會從「訊息送不出去」
    /// 反推自己被檢舉了。檢舉人那側不顯示未讀、也不推播。
    /// </summary>
    public HashSet<string> GetFrozenRoomIds(string userId, ICollection<string>? scope = null)
    {
        if (db == null)
        {
            return [];
        }

        var userTarget = ReportTargetType.USER.ToString();
        var resolved = ReportStatus.RESOLVED.ToString();
        var selfHarm = ReportCategory.SELF_HARM.ToString();
        var query = db.ChatRoomUsers.AsNoTracking()
            .Where(peer => peer.UserId != userId
                           && db.ChatRoomUsers.Any(me => me.ChatRoomId == peer.ChatRoomId && me.UserId == userId)
                           && db.Reports.Any(r => r.ReporterId == userId
                                                  && r.TargetType == userTarget
                                                  && r.Status == resolved
                                                  && r.Category != selfHarm
                                                  && r.ReportedUserId == peer.UserId));

        if (scope != null)
        {
            query = query.Where(peer => scope.Contains(peer.ChatRoomId));
        }

        return query.Select(peer => peer.ChatRoomId).Distinct().ToHashSet();
    }

    /// <summary>
    /// 送出一則訊息之前要知道的事，一次問完。
    ///
    /// 以前這是五趟資料庫：是不是成員、有沒有因檢舉凍結、有沒有閒置到期、
    /// 對方帳號還在不在、最後為了推未讀通知再問一次這間房有誰。五個問題
    /// 問的其實是同一批資料（這間房的成員，連同每個人的帳號狀態），
    /// 而後端到資料庫一趟要 50–75 毫秒——每送一句話，光是這幾項檢查就佔了四分之一秒。
    ///
    /// 規則一條都沒少，只是一起問：
    ///  ・IsMember：呼叫者在不在這間房
    ///  ・IsFrozen：呼叫者檢舉這間房的對方、後台認定成立（與 GetFrozenRoomIds 同一條規則）
    ///  ・IsExpired：閒置到期被鎖定。跟凍結刻意分開回報——兩者都讓房間唯讀，
    ///    但原因完全不同，前端要顯示不一樣的說明，混在一起只會對使用者說錯話
    ///  ・PeerState：對方的帳號怎麼了（見 PeerStateOf）
    ///  ・PeerIds：除了自己以外的成員，送出之後推「這間房有新訊息」用
    /// </summary>
    public ChatSendGate GetSendGate(string userId, string chatRoomId)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(chatRoomId))
        {
            return ChatSendGate.NotAMember;
        }

        if (db == null)
        {
            // 檔案模式沒有檢舉、到期、帳號狀態這些表，只剩成員資格
            return new ChatSendGate(
                IsRoomMember(userId, chatRoomId), false, false, null,
                GetRoomMemberIds(chatRoomId).Where(id => id != userId).Distinct().ToList());
        }

        var rows = SendGateQuery(db, chatRoomId, userId).ToList();

        // 一人房（對方已經退出）、或對方那列使用者資料不在：都不在「對方帳號狀態」這條規則裡
        var peer = rows.FirstOrDefault(x => x.UserId != userId && x.HasAccount);
        var peerState = peer == null
                        || AccountStateService.IsActive(peer.Status, peer.SuspendedUntil, DateTimeOffset.UtcNow)
            ? null
            : peer.Status;

        return new ChatSendGate(
            IsMember: rows.Any(x => x.UserId == userId),
            IsFrozen: rows.Any(x => x.ReportedByCaller),
            IsExpired: rows.Any(x => x.RoomExpired),
            PeerState: peerState,
            PeerIds: rows.Where(x => x.UserId != userId).Select(x => x.UserId).Distinct().ToList());
    }

    /// <summary>
    /// GetSendGate 的那一句查詢：這間房每個成員一列（實際上就是兩列）。
    /// 獨立成靜態方法是為了讓 QueryTranslationTests 能交給真的 PostgreSQL 驅動翻成 SQL。
    /// </summary>
    internal static IQueryable<SendGateRow> SendGateQuery(AppDbContext context, string chatRoomId, string callerId)
    {
        var userTarget = ReportTargetType.USER.ToString();
        var resolved = ReportStatus.RESOLVED.ToString();
        var selfHarm = ReportCategory.SELF_HARM.ToString();

        return from member in context.ChatRoomUsers.AsNoTracking()
               where member.ChatRoomId == chatRoomId
               join account in context.Users.AsNoTracking() on member.UserId equals account.Id into accounts
               from account in accounts.DefaultIfEmpty()
               select new SendGateRow
               {
                   UserId = member.UserId,
                   HasAccount = account != null,
                   Status = account != null ? account.Status : null,
                   SuspendedUntil = account != null ? account.SuspendedUntil : null,
                   RoomExpired = context.ChatRooms.Any(r => r.Id == member.ChatRoomId && r.ExpiredAt != null),
                   ReportedByCaller = member.UserId != callerId
                                      && context.Reports.Any(r => r.ReporterId == callerId
                                                                  && r.TargetType == userTarget
                                                                  && r.Status == resolved
                                                                  && r.Category != selfHarm
                                                                  && r.ReportedUserId == member.UserId),
               };
    }

    internal sealed class SendGateRow
    {
        public string UserId { get; init; } = "";
        public bool HasAccount { get; init; }
        public string? Status { get; init; }
        public DateTimeOffset? SuspendedUntil { get; init; }
        public bool RoomExpired { get; init; }
        public bool ReportedByCaller { get; init; }
    }

    /// <summary>
    /// 這間房的對方怎麼了。null＝正常，其餘是 AccountStatus 的字串。
    ///
    /// 為什麼要擋送出這一側：被處置的那個人自己在 Program.cs 的中介軟體就被
    /// 401 擋住了，但另一邊完全不受影響——他照常打字、照常看到訊息送出去，
    /// 而對面永遠不會讀到。那比「不能傳」更糟，因為他不知道。
    /// </summary>
    public string? PeerStateOf(string userId, string chatRoomId)
        // 規則只有一份，在 GetSendGate 裡：一人房（對方已經退出）不在這條規則內
        => GetSendGate(userId, chatRoomId).PeerState;

    /// <summary>對方還收不收得到訊息。null 以外的狀態都收不到。</summary>
    public bool IsPeerActive(string userId, string chatRoomId) => PeerStateOf(userId, chatRoomId) == null;

    /// <summary>
    /// 開一間聊天室。
    ///
    /// 這支只由 MatchService.CompleteMatch 在「雙方都按了同頻」之後呼叫。
    /// 先前另外有一支 POST /api/chats 讓呼叫者自己決定成員，而它只檢查
    /// 「清單裡有沒有你自己」——任何人從公開的樹洞撈到 user id 就能直接
    /// 私訊任何人，被封鎖的人換一個 sourceId 就能開新房間繼續騷擾，
    /// 還能把第三個人硬拉進同一間房。那支端點已經移除。
    ///
    /// 不變條件寫在這裡而不是呼叫端：呼叫端會增加，而這些條件一旦被繞過，
    /// 代價是使用者被騷擾。
    /// </summary>
    public ChatRoom CreateRoom(List<string> userIds, string sourceType, string sourceId)
    {
        var orderedUserIds = userIds.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().Order().ToList();

        // 一對一。多人房沒有任何合法來源，出現就代表呼叫端有問題。
        if (orderedUserIds.Count != 2)
        {
            throw new InvalidOperationException(
                $"聊天室只能是一對一，收到 {orderedUserIds.Count} 位成員。");
        }

        // 任一方封鎖過對方就不開。配對那側已經把互相封鎖的人排除在候選之外，
        // 所以正常流程走不到這裡——這是防止日後新增的呼叫端繞過封鎖。
        if (db != null)
        {
            var a = orderedUserIds[0];
            var b = orderedUserIds[1];
            var blocked = db.UserBlocks.AsNoTracking().Any(x =>
                (x.BlockerId == a && x.BlockedId == b) ||
                (x.BlockerId == b && x.BlockedId == a));
            if (blocked)
            {
                throw new InvalidOperationException("雙方之間存在封鎖關係，不開聊天室。");
            }
        }

        // 任一方已經滿了就不開。上限算的是「還沒到期的房間」——到期被鎖的那些
        // 已經不能再聊，再把它們算進額度等於逼人先去一間一間退出才能認識新的人。
        if (db != null)
        {
            var max = partnerLimit();
            var full = orderedUserIds
                .Where(id => db.ChatRoomUsers.AsNoTracking().Count(cru =>
                    cru.UserId == id
                    && db.ChatRooms.Any(r => r.Id == cru.ChatRoomId && r.ExpiredAt == null)) >= max)
                .ToList();
            if (full.Count > 0)
            {
                throw new ChatPartnerLimitReachedException(max, full);
            }
        }

        // 任一方的帳號不能用就不開。候選池那側已經擋掉非 ACTIVE 的人，但牌是先發
        // 後滑的：卡片發到手上之後對方才被封鎖／註銷，右滑仍然走得到這裡，於是
        // 配對成立、房間開起來、通知送出去，而房裡那個人再也不會回話。
        // 停權中的人同樣不開，期滿之後他會回到候選池，到時候再配一次就是了。
        var inactive = orderedUserIds
            .Where(x => !AccountStateService.IsActive(db, storage, x, DateTimeOffset.UtcNow))
            .ToList();
        if (inactive.Count > 0)
        {
            throw new InvalidOperationException(
                $"帳號目前無法使用，不開聊天室：{string.Join("、", inactive)}。");
        }

        if (db != null)
        {
            var candidateRoomIds = db.ChatRooms.AsNoTracking()
                .Where(x => x.SourceId == sourceId && x.SourceType == sourceType)
                .Select(x => x.Id)
                .ToList();
            foreach (var candidateRoomId in candidateRoomIds)
            {
                var existingUsers = db.ChatRoomUsers.AsNoTracking()
                    .Where(x => x.ChatRoomId == candidateRoomId)
                    .Select(x => x.UserId)
                    .Order()
                    .ToList();
                if (existingUsers.SequenceEqual(orderedUserIds))
                {
                    return BuildRoom(candidateRoomId)!;
                }
            }

            var room = new ChatRoomRecord
            {
                Id = $"chat_{Guid.NewGuid():N}",
                SourceType = sourceType,
                SourceId = sourceId
            };
            db.ChatRooms.Add(room);
            db.ChatRoomUsers.AddRange(orderedUserIds.Select(userId => new ChatRoomUserRecord
            {
                Id = $"chat_user_{Guid.NewGuid():N}",
                ChatRoomId = room.Id,
                UserId = userId
            }));
            db.SaveChanges();
            return BuildRoom(room.Id)!;
        }

        var existing = storage.ReadCollection<ChatRoom>("chatRooms")
            .FirstOrDefault(x => x.SourceId == sourceId && x.UserIds.Order().SequenceEqual(orderedUserIds));

        if (existing != null)
        {
            return existing;
        }

        var fileRoom = new ChatRoom
        {
            Id = $"chat_{Guid.NewGuid():N}",
            UserIds = orderedUserIds,
            SourceType = sourceType,
            SourceId = sourceId
        };
        return storage.InsertOne("chatRooms", fileRoom);
    }

    // 一次最多回傳的訊息數：只取最近這批，避免老房間把整段歷史全撈出來。
    private const int DefaultMessageLimit = 50;
    private const int MaxMessageLimit = 200;

    /// <summary>
    /// 取聊天室訊息：預設只回最近 <see cref="DefaultMessageLimit"/> 則。
    /// 先以時間倒序取最新一批，再正序回傳給前端顯示。
    ///
    /// 不依發話者的帳號狀態過濾：對方被封鎖之後把他說過的話從歷史裡抽掉，
    /// 剩下的是一段只有自己在講話的對話，連自己當初為什麼那樣回都看不懂了。
    /// 而且被害人常常正需要那段紀錄去檢舉或報案。見類別上方的說明。
    ///
    /// before 有值＝只要這個時間點「之前」的訊息，往上滑載入更早的那一頁用。
    /// 以前沒有這個參數：進房只拿得到最近 50 則，而且沒有任何辦法再往前——
    /// 聊超過 50 則的對話，前面那些在 App 裡就看不到了。
    /// 游標用時間而不是 id：chat_messages 的 id 是隨機字串，沒有先後。
    /// </summary>
    public List<ChatMessage> GetMessages(string chatRoomId, int limit = DefaultMessageLimit, DateTimeOffset? before = null)
    {
        limit = Math.Clamp(limit, 1, MaxMessageLimit);

        if (db != null)
        {
            var query = db.ChatMessages.AsNoTracking().Where(x => x.ChatRoomId == chatRoomId);
            if (before.HasValue) query = query.Where(x => x.CreatedAt < before.Value);

            return query
                .OrderByDescending(x => x.CreatedAt)
                .Take(limit)
                .ToList()
                .OrderBy(x => x.CreatedAt)
                .Select(x => x.ToDomain())
                .ToList();
        }

        return storage.ReadCollection<ChatMessage>("chatMessages")
            .Where(x => x.ChatRoomId == chatRoomId && (!before.HasValue || x.CreatedAt < before.Value))
            .OrderByDescending(x => x.CreatedAt)
            .Take(limit)
            .OrderBy(x => x.CreatedAt)
            .ToList();
    }

    public ChatMessage SendMessage(
        string chatRoomId, string senderId, string content, string? quotedMessageId = null)
    {
        var id = $"message_{Guid.NewGuid():N}";
        var quote = ResolveQuote(chatRoomId, quotedMessageId);

        if (db != null)
        {
            var messageRecord = new ChatMessageRecord
            {
                Id = id,
                ChatRoomId = chatRoomId,
                SenderId = senderId,
                Content = content.Trim(),
                QuotedMessageId = quote?.Id,
                QuotedSenderName = quote?.SenderName,
                QuotedContent = quote?.Content
            };
            db.ChatMessages.Add(messageRecord);
            db.SaveChanges();
            return messageRecord.ToDomain();
        }

        var message = new ChatMessage
        {
            Id = id,
            ChatRoomId = chatRoomId,
            SenderId = senderId,
            Content = content.Trim(),
            QuotedMessageId = quote?.Id,
            QuotedSenderName = quote?.SenderName,
            QuotedContent = quote?.Content
        };
        return storage.InsertOne("chatMessages", message);
    }

    /// <summary>
    /// 引用的是誰、說了什麼，全部由伺服器查。
    ///
    /// 這三欄以前整組由客戶端送上來，彼此之間沒有對帳：quotedMessageId 指向 A，
    /// quotedSenderName 寫 B，quotedContent 寫一段 B 從來沒說過的話，照樣會被存下來。
    /// 做出來的東西看起來就是對方親口說過的句子，可以拿去檢舉或用來騷擾——
    /// 而且它真的存在資料庫裡，事後調閱也是這樣。
    ///
    /// 房間不對就不給引用：不限定的話，任何人都能把自己別間房的訊息「搬」到這一間，
    /// 等於把第三人的私訊轉貼給無關的人看。
    ///
    /// 名字即時從 users 取，和樹洞同一條規則（RantService.WithCurrentNames）：
    /// 存下來的那一份是發話當下的稽核紀錄，顯示用的要是現在的名字。
    /// </summary>
    private (string Id, string SenderName, string Content)? ResolveQuote(string chatRoomId, string? quotedMessageId)
    {
        var id = quotedMessageId?.Trim();
        if (string.IsNullOrEmpty(id))
        {
            return null;
        }

        // 訊息連同發話者現在的名字一起拿：以前是兩趟（先訊息、再拿名字）
        var quoted = db != null
            ? QuoteQuery(db, chatRoomId, id).FirstOrDefault()
            : storage.ReadCollection<ChatMessage>("chatMessages")
                .Where(x => x.Id == id && x.ChatRoomId == chatRoomId)
                .Select(x => new QuoteRow
                {
                    Id = x.Id,
                    Content = x.Content,
                    IsRecalled = x.IsRecalled,
                    Nickname = storage.ReadCollection<User>("users").FirstOrDefault(u => u.Id == x.SenderId)?.Nickname,
                })
                .FirstOrDefault();

        if (quoted == null)
        {
            return null;
        }

        var nickname = quoted.Nickname;

        // 收回的訊息不能靠引用復活。原本那段話由客戶端自己填，收回之後照樣引用得出來。
        var content = quoted.IsRecalled ? RecalledQuoteText : quoted.Content;

        return (
            quoted.Id,
            Truncate(string.IsNullOrWhiteSpace(nickname) ? "同頻使用者" : nickname.Trim(), 100),
            // quoted_content 是 varchar(2000)。舊訊息裡有整串 base64 的（最長 120 KB），
            // 不截斷的話引用一則就是一個 Npgsql 例外。
            Truncate(content, 2000));
    }

    internal const string LeftUserName = "已離開的使用者";

    /// <summary>
    /// 引用到一則已收回的訊息時，引用那一欄存的字。前端有同一句（chat/api.ts 的 RECALLED_QUOTE），
    /// 即時收到收回事件時用它蓋掉畫面上的引用，兩邊要一起改。
    /// </summary>
    internal const string RecalledQuoteText = "（訊息已收回）";
    private const string DeletedStatus = nameof(AccountStatus.DELETED);

    /// <summary>被引用的那一則，限定在這間房裡。發話者的帳號不在了就沒有名字（顯示時退回「同頻使用者」）。</summary>
    internal static IQueryable<QuoteRow> QuoteQuery(AppDbContext context, string chatRoomId, string messageId)
        => from message in context.ChatMessages.AsNoTracking()
           where message.Id == messageId && message.ChatRoomId == chatRoomId
           join sender in context.Users.AsNoTracking() on message.SenderId equals sender.Id into senders
           from sender in senders.DefaultIfEmpty()
           select new QuoteRow
           {
               Id = message.Id,
               Content = message.Content,
               IsRecalled = message.IsRecalled,
               // 刪除帳號（含寬限期）的人在對話裡一律叫「已離開的使用者」：寬限期內暱稱還沒清，但不該再露出來
               Nickname = sender == null ? null
                   : sender.Status == DeletedStatus ? LeftUserName
                   : sender.Nickname,
           };

    internal sealed class QuoteRow
    {
        public string Id { get; init; } = "";
        public string Content { get; init; } = "";
        public bool IsRecalled { get; init; }
        public string? Nickname { get; init; }
    }

    private static string Truncate(string value, int max)
        => value.Length <= max ? value : value[..max];

    // 收回訊息：限本人、限發出後 2 分鐘內
    public ChatMessage? RecallMessage(string messageId, string callerId)
    {
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-2);

        if (db != null)
        {
            var record = db.ChatMessages.FirstOrDefault(x => x.Id == messageId);
            if (record == null || record.SenderId != callerId || record.CreatedAt < cutoff)
            {
                return null;
            }
            record.IsRecalled = true;
            record.Content = "";

            // 引用它的回覆各自存了一份原文（quoted_content）。只清本尊的話，
            // 畫面寫著「訊息已收回」，那段話卻還留在別人的回覆裡。跟上面同一次存檔，不會只做一半。
            var quoting = db.ChatMessages
                .Where(x => x.ChatRoomId == record.ChatRoomId && x.QuotedMessageId == messageId)
                .ToList();
            foreach (var reply in quoting)
            {
                reply.QuotedContent = RecalledQuoteText;
            }

            db.SaveChanges();
            return record.ToDomain();
        }

        var existing = storage.ReadCollection<ChatMessage>("chatMessages")
            .FirstOrDefault(x => x.Id == messageId);
        if (existing == null || existing.SenderId != callerId || existing.CreatedAt < cutoff)
        {
            return null;
        }
        var all = storage.ReadCollection<ChatMessage>("chatMessages");
        ChatMessage? updated = null;
        foreach (var m in all)
        {
            if (m.Id == messageId)
            {
                m.IsRecalled = true;
                m.Content = "";
                updated = m;
            }
            else if (m.ChatRoomId == existing.ChatRoomId && m.QuotedMessageId == messageId)
            {
                m.QuotedContent = RecalledQuoteText;
            }
        }
        storage.WriteCollection("chatMessages", all);
        return updated;
    }

    public List<ChatMemberSetting> GetMemberSettings(string userId)
    {
        if (db != null)
        {
            return db.ChatMemberSettings.AsNoTracking()
                .Where(x => x.UserId == userId)
                .ToList()
                .Select(ToSetting)
                .ToList();
        }
        return storage.ReadCollection<ChatMemberSettingRecord>("chatMemberSettings")
            .Where(x => x.UserId == userId)
            .Select(ToSetting)
            .ToList();
    }

    public ChatMemberSetting UpdateMemberSetting(string userId, string chatRoomId, string? noteName, bool? pinned, bool? muted)
    {
        void Apply(ChatMemberSettingRecord r)
        {
            if (noteName != null) r.NoteName = string.IsNullOrWhiteSpace(noteName) ? null : noteName.Trim();
            if (pinned.HasValue)
            {
                // 只有「從沒釘變成釘」才記時間，重複送 pinned=true 不會把自己頂到最前面。
                // 取消釘選時清空，下次再釘就是新的時間。
                if (pinned.Value && !r.Pinned) r.PinnedAt = DateTimeOffset.UtcNow;
                else if (!pinned.Value) r.PinnedAt = null;
                r.Pinned = pinned.Value;
            }
            if (muted.HasValue) r.Muted = muted.Value;
            r.UpdatedAt = DateTimeOffset.UtcNow;
        }

        if (db != null)
        {
            var rec = db.ChatMemberSettings.FirstOrDefault(x => x.UserId == userId && x.ChatRoomId == chatRoomId);
            if (rec == null)
            {
                rec = new ChatMemberSettingRecord { Id = $"cms_{Guid.NewGuid():N}", UserId = userId, ChatRoomId = chatRoomId };
                Apply(rec);
                db.ChatMemberSettings.Add(rec);
            }
            else
            {
                Apply(rec);
            }
            db.SaveChanges();
            return ToSetting(rec);
        }

        var list = storage.ReadCollection<ChatMemberSettingRecord>("chatMemberSettings");
        var item = list.FirstOrDefault(x => x.UserId == userId && x.ChatRoomId == chatRoomId);
        if (item == null)
        {
            item = new ChatMemberSettingRecord { Id = $"cms_{Guid.NewGuid():N}", UserId = userId, ChatRoomId = chatRoomId };
            Apply(item);
            storage.InsertOne("chatMemberSettings", item);
        }
        else
        {
            storage.UpdateOne<ChatMemberSettingRecord>("chatMemberSettings", item.Id, Apply);
            Apply(item);
        }
        return ToSetting(item);
    }

    public void BlockUser(string blockerId, string blockedId)
    {
        if (string.IsNullOrWhiteSpace(blockedId)) return;
        if (db != null)
        {
            if (!db.UserBlocks.Any(x => x.BlockerId == blockerId && x.BlockedId == blockedId))
            {
                db.UserBlocks.Add(new UserBlockRecord { Id = $"block_{Guid.NewGuid():N}", BlockerId = blockerId, BlockedId = blockedId });
                db.SaveChanges();
            }
            return;
        }
        var blocks = storage.ReadCollection<UserBlockRecord>("userBlocks");
        if (!blocks.Any(x => x.BlockerId == blockerId && x.BlockedId == blockedId))
        {
            storage.InsertOne("userBlocks", new UserBlockRecord { Id = $"block_{Guid.NewGuid():N}", BlockerId = blockerId, BlockedId = blockedId });
        }
    }

    /// <summary>
    /// 把「這筆檢舉是在哪一間房發生的」記進 chat_reports。
    ///
    /// 要知道的事：目前沒有任何程式碼讀這張表。統一檢舉流程（Report.cs）本來就是
    /// 設計來取代 rant_reports / chat_reports 的，後台只查 reports 那一張，而
    /// reports 對 USER 標的存的快照只有「暱稱：某某」——所以審核的人看不到任何
    /// 對話內容。檢舉成立會讓對話變成唯讀、通常也伴隨停權，那個判斷目前是在
    /// 沒有證據的情況下做的。
    ///
    /// 留著這支是因為房號是日後把證據接上去的唯一線索（reports.context_snapshot
    /// 已經存在，後台也已經會顯示它，缺的是把對話寫進去這一步）。
    /// </summary>
    public void ReportUser(string reporterId, string reportedUserId, string chatRoomId, string? reason)
    {
        var rec = new ChatReportRecord
        {
            Id = $"creport_{Guid.NewGuid():N}",
            ReporterId = reporterId,
            ReportedUserId = reportedUserId,
            ChatRoomId = chatRoomId,
            Reason = reason
        };
        if (db != null) { db.ChatReports.Add(rec); db.SaveChanges(); return; }
        storage.InsertOne("chatReports", rec);
    }

    public void LeaveRoom(string userId, string chatRoomId)
    {
        if (db != null)
        {
            var membership = db.ChatRoomUsers.Where(x => x.ChatRoomId == chatRoomId && x.UserId == userId).ToList();
            if (membership.Count > 0) { db.ChatRoomUsers.RemoveRange(membership); db.SaveChanges(); }
            return;
        }
        var rooms = storage.ReadCollection<ChatRoom>("chatRooms");
        var room = rooms.FirstOrDefault(x => x.Id == chatRoomId);
        if (room != null && room.UserIds.Remove(userId)) storage.WriteCollection("chatRooms", rooms);
    }

    private static ChatMemberSetting ToSetting(ChatMemberSettingRecord r) => new()
    {
        ChatRoomId = r.ChatRoomId,
        NoteName = r.NoteName,
        Pinned = r.Pinned,
        Muted = r.Muted,
        PinnedAt = r.PinnedAt
    };

    /// <summary>
    /// 聊天列表一次要的全部資料：房間、對方的暱稱與照片、最後一則訊息。
    ///
    /// 先前前端是「房間列表 → 每間房各打一次 /messages + 每個對方各打一次
    /// /profile」，30 間房就是 60 幾個請求。瀏覽器對同一來源只開 6 條連線，
    /// 實測單一請求 54-331ms，但擠在一起時中位數變成 4,353ms——95% 的時間
    /// 都在排隊。而那 60 個請求問的只是「最後一則訊息是什麼、對方是誰」。
    ///
    /// 這裡用 4 個查詢回答完：房間、成員、對方的使用者資料、每房最後一則訊息。
    /// 進房後仍走原本的 GetMessages，這支只服務列表。
    /// </summary>
    public List<ChatRoomOverview> GetRoomOverviews(string userId)
    {
        if (db == null)
        {
            return GetRoomsByUser(userId)
                .Select(room => new ChatRoomOverview(room, PeerOf(room, userId), null, null, null, false, null))
                .ToList();
        }

        var rooms = GetRoomsByUser(userId);
        if (rooms.Count == 0)
        {
            return [];
        }

        var roomIds = rooms.Select(x => x.Id).ToList();

        // 檢舉過的對象：那幾間房在列表上要標出來，點進去也只能唯讀
        var frozen = GetFrozenRoomIds(userId, roomIds);

        // 每間房的最後一則：用相關子查詢比對該房的最大 created_at，
        // 吃得到既有的 ix_chat_messages_room_created 索引。
        var lastMessages = db.ChatMessages.AsNoTracking()
            .Where(m => roomIds.Contains(m.ChatRoomId)
                        && m.CreatedAt == db.ChatMessages
                            .Where(x => x.ChatRoomId == m.ChatRoomId)
                            .Max(x => x.CreatedAt))
            .ToList()
            // 同一毫秒有兩則時會各回一筆，取其一即可
            .GroupBy(m => m.ChatRoomId)
            .ToDictionary(g => g.Key, g => g.First().ToDomain());

        var peerIds = rooms
            .Select(room => PeerOf(room, userId))
            .Where(id => id != null)
            .Select(id => id!)
            .Distinct()
            .ToList();

        // 列表只用得到暱稱與第一張照片，不要整包 User（那裡面有興趣、個性、
        // 外貌等幾十個欄位，而且照片可能是 base64）
        // status 與 suspended_until 一起拿：判斷對方還能不能收訊息要用，
        // 而這一趟本來就要跑，不值得為它多一次往返。
        var now = DateTimeOffset.UtcNow;
        var peers = db.Users.AsNoTracking()
            .Where(u => peerIds.Contains(u.Id))
            .Select(u => new { u.Id, u.Nickname, u.PhotoDataUrls, u.Status, u.SuspendedUntil })
            .ToList()
            .ToDictionary(
                u => u.Id,
                u => (
                    // 刪除帳號的人（寬限期內資料還在）不再露出暱稱與照片
                    Nickname: u.Status == DeletedStatus ? LeftUserName : u.Nickname,
                    Photo: u.Status == DeletedStatus ? null : u.PhotoDataUrls.FirstOrDefault(),
                    // 停權到期的人已經回來了，狀態欄位還停在 SUSPENDED 是正常的
                    // （寫回 ACTIVE 的排程不是期限一到就跑），所以要 IsActive 說了算。
                    State: AccountStateService.IsActive(u.Status, u.SuspendedUntil, now) ? null : u.Status));

        return rooms.Select(room =>
        {
            var peerId = PeerOf(room, userId);
            var peer = peerId != null && peers.TryGetValue(peerId, out var p) ? p : default;
            return new ChatRoomOverview(
                room,
                peerId,
                peer.Nickname,
                peer.Photo,
                ToPreview(lastMessages.GetValueOrDefault(room.Id)),
                frozen.Contains(room.Id),
                // 查不到那個人（資料被清掉）也當成不能傳——送出去不會有人收到。
                // 說不出是哪一種，就用 DELETED：那是「這個人不在了」最接近的說法。
                peerId != null && peers.ContainsKey(peerId)
                    ? peer.State
                    : AccountStatus.DELETED.ToString());
        }).ToList();
    }

    /// <summary>
    /// 一次算完所有房間的未讀數。
    ///
    /// 水位是 COALESCE(last_read_at, joined_at)：沒標記過的房從加入時間起算。
    /// 自己發的不算、已收回的不算——收回後內容已清空，為它亮紅點沒有意義。
    ///
    /// 拆成兩句：先取每間房的水位，再用「(房號 = X AND 時間 > X 的水位) OR …」
    /// 一次數完。不能改用所有房間裡最早的水位當共同下限——只要有一間房從沒被
    /// 打開過，那個下限就永遠停在 joined_at，每次查詢都把這個人名下所有房間的
    /// 全部歷史訊息撈回來，而 /unread 在掛載、連上、重連、回前景都會被呼叫。
    ///
    /// 第二句的 WHERE 與 GROUP BY 實際產生的 SQL 已確認整句下到 Postgres
    /// （Observability__EfCommandLogging=true 可以自己看）。
    /// </summary>
    public Dictionary<string, int> CountUnread(string userId, List<string> roomIds)
    {
        if (db == null || roomIds.Count == 0)
        {
            return [];
        }

        var watermarks = db.ChatRoomUsers.AsNoTracking()
            .Where(u => u.UserId == userId && roomIds.Contains(u.ChatRoomId))
            .Select(u => new { u.ChatRoomId, At = u.LastReadAt ?? u.JoinedAt })
            .ToList()
            .ToDictionary(x => x.ChatRoomId, x => x.At);

        if (watermarks.Count == 0)
        {
            return [];
        }

        // 每間房各自受自己的水位限制，組成 (房號 = X AND 時間 > X 的水位) OR (...) 。
        //
        // 不能用「所有房間裡最早的水位」當共同下限：只要有一間房從沒被打開過
        // （水位退回 joined_at），那個下限就永遠不會前進，於是每次查詢都把這個人
        // 名下所有房間的全部歷史訊息撈回記憶體——而 /unread 在掛載、連上、重連、
        // 回前景都會被呼叫。
        var predicate = PredicateFalse<ChatMessageRecord>();
        foreach (var (roomId, watermark) in watermarks)
        {
            var id = roomId;
            var at = watermark;
            predicate = Or(predicate, m => m.ChatRoomId == id && m.CreatedAt > at);
        }

        return db.ChatMessages.AsNoTracking()
            .Where(m => m.SenderId != userId && !m.IsRecalled)
            .Where(predicate)
            .GroupBy(m => m.ChatRoomId)
            .Select(g => new { RoomId = g.Key, Count = g.Count() })
            .ToList()
            .ToDictionary(x => x.RoomId, x => x.Count);
    }

    /// <summary>一間房的成員 id。廣播「某房有新訊息」時要用來找收件人。</summary>
    public List<string> GetRoomMemberIds(string chatRoomId)
    {
        if (db != null)
        {
            return db.ChatRoomUsers.AsNoTracking()
                .Where(x => x.ChatRoomId == chatRoomId)
                .Select(x => x.UserId)
                .ToList();
        }

        return storage.ReadCollection<ChatRoom>("chatRooms")
            .FirstOrDefault(x => x.Id == chatRoomId)?.UserIds ?? [];
    }

    private static System.Linq.Expressions.Expression<Func<T, bool>> PredicateFalse<T>() => _ => false;

    /// <summary>把兩個述詞用 OR 接起來，參數重新繫結到同一個，EF 才翻得出單一 WHERE。</summary>
    private static System.Linq.Expressions.Expression<Func<T, bool>> Or<T>(
        System.Linq.Expressions.Expression<Func<T, bool>> left,
        System.Linq.Expressions.Expression<Func<T, bool>> right)
    {
        var parameter = System.Linq.Expressions.Expression.Parameter(typeof(T), "x");
        var body = System.Linq.Expressions.Expression.OrElse(
            new ParameterRebinder(left.Parameters[0], parameter).Visit(left.Body),
            new ParameterRebinder(right.Parameters[0], parameter).Visit(right.Body));
        return System.Linq.Expressions.Expression.Lambda<Func<T, bool>>(body, parameter);
    }

    private sealed class ParameterRebinder(
        System.Linq.Expressions.ParameterExpression from,
        System.Linq.Expressions.ParameterExpression to) : System.Linq.Expressions.ExpressionVisitor
    {
        protected override System.Linq.Expressions.Expression VisitParameter(
            System.Linq.Expressions.ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }

    /// <summary>每個有未讀的房間與其未讀數。沒有未讀的房間不會出現在結果裡。</summary>
    public Dictionary<string, int> GetUnreadCounts(string userId)
    {
        if (db == null)
        {
            return [];
        }

        // 凍結的房間不算未讀：回不了的對話亮紅點，只會逼使用者一再點進去
        // 看同一句「對方已經被處置」。
        var roomIds = GetRoomIdsByUser(userId);
        var frozen = GetFrozenRoomIds(userId, roomIds);
        if (frozen.Count > 0)
        {
            roomIds = roomIds.Where(id => !frozen.Contains(id)).ToList();
        }

        return CountUnread(userId, roomIds);
    }

    /// <summary>
    /// 把一間房標成已讀。
    ///
    /// 水位取「這間房目前最後一則訊息的時間」而不是 now()：還在寫入途中、
    /// 尚未 commit 的訊息不會被誤標成已讀（它的 created_at 會大於這個水位）。
    /// 水位只前進不後退，所以重複呼叫、亂序抵達都安全。
    /// </summary>
    public bool MarkRoomRead(string chatRoomId, string userId)
    {
        if (db == null)
        {
            return true;
        }

        var watermark = db.ChatMessages.AsNoTracking()
            .Where(m => m.ChatRoomId == chatRoomId)
            .Max(m => (DateTimeOffset?)m.CreatedAt);

        if (watermark == null)
        {
            return true;
        }

        db.ChatRoomUsers
            .Where(x => x.ChatRoomId == chatRoomId
                        && x.UserId == userId
                        && (x.LastReadAt == null || x.LastReadAt < watermark))
            .ExecuteUpdate(s => s.SetProperty(x => x.LastReadAt, watermark));

        return true;
    }

    /// <summary>
    /// 把最後一則訊息折成「預覽」再回傳。
    ///
    /// 列表只會顯示一行字，但訊息內容可能是整串 base64——實測資料庫裡最長的
    /// 一則有 122,931 個字元。不折的話，列表為了印一句「你傳了一張圖片」
    /// 就要下載 120 KB。網址型的媒體也沒必要整串傳，前端的 formatMessagePreview
    /// 本來就看得懂 [image] / [audio] 這種標記。
    /// </summary>
    private static ChatMessage? ToPreview(ChatMessage? message)
    {
        if (message == null)
        {
            return null;
        }

        var content = message.Content.Trim();
        if (content.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) || IsMediaUrl(content, ImageExtensions))
        {
            content = "[image]";
        }
        else if (content.StartsWith("data:audio/", StringComparison.OrdinalIgnoreCase) || IsMediaUrl(content, AudioExtensions))
        {
            content = "[audio]";
        }
        else if (content.Length > PreviewLength)
        {
            content = content[..PreviewLength];
        }

        return new ChatMessage
        {
            Id = message.Id,
            ChatRoomId = message.ChatRoomId,
            SenderId = message.SenderId,
            Content = content,
            CreatedAt = message.CreatedAt,
            IsRecalled = message.IsRecalled,
            // 引用欄位列表用不到，不帶出去
        };
    }

    private const int PreviewLength = 120;
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp", ".gif"];
    private static readonly string[] AudioExtensions = [".mp3", ".webm", ".wav", ".m4a", ".ogg"];

    private static bool IsMediaUrl(string content, string[] extensions)
    {
        if (!content.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !content.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var path = content.Split('?')[0];
        return extensions.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
    }

    private static string? PeerOf(ChatRoom room, string userId)
        => room.UserIds.FirstOrDefault(id => id != userId);

    private ChatRoom? BuildRoom(string roomId)
    {
        if (db == null)
        {
            return null;
        }

        var room = db.ChatRooms.AsNoTracking().FirstOrDefault(x => x.Id == roomId);
        if (room == null)
        {
            return null;
        }

        var users = db.ChatRoomUsers.AsNoTracking()
            .Where(x => x.ChatRoomId == roomId)
            .ToList();
        return room.ToDomain(users);
    }
}

/// <summary>
/// 聊天列表一次要的資料。對方不存在或房間還沒有訊息時，後三個欄位會是 null，
/// 前端照既有的退場邏輯處理（暱稱退回「同頻對話 xxxx」、預覽顯示「還沒開始聊天」）。
/// </summary>
/// <summary>送訊息前的檢查結果，見 ChatService.GetSendGate。</summary>
public sealed record ChatSendGate(
    bool IsMember,
    bool IsFrozen,
    bool IsExpired,
    /// <summary>null＝正常，其餘是 AccountStatus 的字串。</summary>
    string? PeerState,
    /// <summary>除了呼叫者以外的成員。</summary>
    List<string> PeerIds)
{
    public static ChatSendGate NotAMember { get; } = new(false, false, false, null, []);
}

public sealed record ChatRoomOverview(
    ChatRoom Room,
    string? PeerUserId,
    string? PeerNickname,
    string? PeerPhotoUrl,
    ChatMessage? LastMessage,
    /// <summary>檢舉已經後台認定成立，這間房對檢舉人唯讀。送出但還沒審的不算。</summary>
    bool Reported,

    /// <summary>
    /// 對方的帳號怎麼了。null＝正常，其餘是 AccountStatus 的字串
    /// （SUSPENDED／BANNED／DELETED）。
    ///
    /// 為什麼帶的是狀態而不是一個布林：三者要對使用者說的話不一樣。
    /// 停權是暫時的、而且真的有人在審，可以說「審核中、請見諒」；
    /// 永久封鎖與自行註銷都沒有人在審，對那兩種說「審核中」就是騙人。
    ///
    /// 房間本身不會因此消失——既有的對話留著是刻意的（見這個檔案開頭那段），
    /// 但「還能打字」是另一回事：訊息送出去也沒有人收得到，而送出的人完全不知道。
    /// </summary>
    string? PeerState = null);
