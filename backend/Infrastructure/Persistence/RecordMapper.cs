using SameDaySocialApp.Domain.Entities;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using MatchType = SameDaySocialApp.Domain.Enums.MatchType;

namespace SameDaySocialApp.Infrastructure.Persistence;

public static class RecordMapper
{
    public static User ToDomain(this UserRecord record)
    {
        return new User
        {
            Id = record.Id,
            Nickname = record.Nickname,
            AgeRange = record.AgeRange,
            Gender = record.Gender,
            LocationArea = record.LocationArea,
            Bio = record.Bio,
            InterestTags = record.InterestTags.ToList(),
            ValueTags = record.ValueTags.ToList(),
            PhotoDataUrls = record.PhotoDataUrls.ToList(),
            Birthday = record.Birthday,
            ResponsePreference = ParseEnum(record.ResponsePreference, ResponseMode.JUST_LISTEN),
            Relationship = record.Relationship,
            PersonalityTags = record.PersonalityTags.ToList(),
            AppearanceTags = record.AppearanceTags.ToList(),
            Height = record.Height,
            Weight = record.Weight,
            Occupation = record.Occupation,
            School = record.School,
            BloodType = record.BloodType,
            DatingGoal = record.DatingGoal,
            LookingFor = record.LookingFor,
            AgeMin = record.AgeMin,
            AgeMax = record.AgeMax,
            DistanceKm = record.DistanceKm,
            PreferredArea = record.PreferredArea,
            Languages = record.Languages.ToList(),
            ActiveTime = record.ActiveTime,
            VoiceFirst = record.VoiceFirst,
            MeetSoon = record.MeetSoon,
            Status = ParseEnum(record.Status, AccountStatus.ACTIVE),
            SuspendedUntil = record.SuspendedUntil,
            StatusReason = record.StatusReason,
            MembershipTier = ParseEnum(record.MembershipTier, MembershipTier.FREE),
            MembershipExpiresAt = record.MembershipExpiresAt,
            EmailVerified = record.EmailVerified,
            PhoneVerified = record.PhoneVerified,
            IdentityVerified = record.IdentityVerified,
            LastActiveAt = record.LastActiveAt,
            CreatedAt = record.CreatedAt
        };
    }

    public static UserRecord ToRecord(this User user)
    {
        return new UserRecord
        {
            Id = user.Id,
            Nickname = user.Nickname,
            AgeRange = user.AgeRange,
            Gender = user.Gender,
            LocationArea = user.LocationArea,
            Bio = user.Bio,
            InterestTags = user.InterestTags.ToArray(),
            ValueTags = user.ValueTags.ToArray(),
            PhotoDataUrls = user.PhotoDataUrls.ToArray(),
            Birthday = user.Birthday,
            ResponsePreference = user.ResponsePreference.ToString(),
            Relationship = user.Relationship,
            PersonalityTags = user.PersonalityTags.ToArray(),
            AppearanceTags = user.AppearanceTags.ToArray(),
            Height = user.Height,
            Weight = user.Weight,
            Occupation = user.Occupation,
            School = user.School,
            BloodType = user.BloodType,
            DatingGoal = user.DatingGoal,
            LookingFor = user.LookingFor,
            AgeMin = user.AgeMin,
            AgeMax = user.AgeMax,
            DistanceKm = user.DistanceKm,
            PreferredArea = user.PreferredArea,
            Languages = user.Languages.ToArray(),
            ActiveTime = user.ActiveTime,
            VoiceFirst = user.VoiceFirst,
            MeetSoon = user.MeetSoon,
            Status = user.Status.ToString(),
            SuspendedUntil = user.SuspendedUntil,
            StatusReason = user.StatusReason,
            MembershipTier = user.MembershipTier.ToString(),
            MembershipExpiresAt = user.MembershipExpiresAt,
            EmailVerified = user.EmailVerified,
            PhoneVerified = user.PhoneVerified,
            IdentityVerified = user.IdentityVerified,
            LastActiveAt = user.LastActiveAt,
            CreatedAt = user.CreatedAt,
            UpdatedAt = DateTimeOffset.UtcNow
        };
    }

    public static Notification ToDomain(this NotificationRecord record)
    {
        return new Notification
        {
            Id = record.Id,
            RecipientId = record.RecipientId,
            Type = record.Type,
            Title = record.Title,
            Body = record.Body,
            LinkType = record.LinkType,
            LinkId = record.LinkId,
            IsRead = record.IsRead,
            CreatedAt = record.CreatedAt
        };
    }

    public static NotificationRecord ToRecord(this Notification notification)
    {
        return new NotificationRecord
        {
            Id = notification.Id,
            RecipientId = notification.RecipientId,
            Type = notification.Type,
            Title = notification.Title,
            Body = notification.Body,
            LinkType = notification.LinkType,
            LinkId = notification.LinkId,
            IsRead = notification.IsRead,
            CreatedAt = notification.CreatedAt
        };
    }

    public static TodayEntry ToDomain(this TodayEntryRecord record)
    {
        return new TodayEntry
        {
            Id = record.Id,
            UserId = record.UserId,
            Content = record.Content,
            EventType = ParseEnum(record.EventType, EventType.RANDOM),
            EmotionTags = record.EmotionTags.Select(x => ParseEnum(x, EmotionTag.CALM)).ToList(),
            ValueTags = record.ValueTags.ToList(),
            InterestTags = record.InterestTags.ToList(),
            ResponseMode = ParseEnum(record.ResponseMode, ResponseMode.JUST_LISTEN),
            Visibility = ParseEnum(record.Visibility, Visibility.MATCH_ONLY),
            CreatedAt = record.CreatedAt
        };
    }

    public static TodayEntryRecord ToRecord(this TodayEntry entry)
    {
        return new TodayEntryRecord
        {
            Id = entry.Id,
            UserId = entry.UserId,
            Content = entry.Content,
            EventType = entry.EventType.ToString(),
            EmotionTags = entry.EmotionTags.Select(x => x.ToString()).ToArray(),
            ValueTags = entry.ValueTags.ToArray(),
            InterestTags = entry.InterestTags.ToArray(),
            ResponseMode = entry.ResponseMode.ToString(),
            Visibility = entry.Visibility.ToString(),
            CreatedAt = entry.CreatedAt
        };
    }

    public static MatchRecord ToDomain(this MatchRecordEntity record)
    {
        return new MatchRecord
        {
            Id = record.Id,
            UserId = record.UserId,
            MatchedUserId = record.MatchedUserId,
            MatchScore = record.MatchScore,
            MatchType = ParseEnum(record.MatchType, MatchType.SAME_EMOTION),
            SharedTags = record.SharedTags.ToList(),
            Reason = record.Reason,
            Icebreaker = record.Icebreaker,
            UserLiked = record.UserLiked,
            MatchedUserLiked = record.MatchedUserLiked,
            PassedAt = record.PassedAt,
            CreatedAt = record.CreatedAt
        };
    }

    public static MatchRecordEntity ToRecord(this MatchRecord match)
    {
        return new MatchRecordEntity
        {
            Id = match.Id,
            UserId = match.UserId,
            MatchedUserId = match.MatchedUserId,
            MatchScore = match.MatchScore,
            MatchType = match.MatchType.ToString(),
            SharedTags = match.SharedTags.ToArray(),
            Reason = match.Reason,
            Icebreaker = match.Icebreaker,
            UserLiked = match.UserLiked,
            MatchedUserLiked = match.MatchedUserLiked,
            PassedAt = match.PassedAt,
            CreatedAt = match.CreatedAt
        };
    }

    public static RantPost ToDomain(this RantPostRecord record, IEnumerable<RantReplyRecord> replies, int likeCount)
    {
        var allReplies = replies.OrderBy(x => x.CreatedAt).ToList();
        var byId = allReplies.ToDictionary(x => x.Id);

        // 子回覆查找表。指向不存在的父親的那些 key 留著無妨：下面只會用
        // 「已經擺好的那一則」的 id 去查，查不到的 key 不會被看到。
        var byParent = allReplies
            .Where(x => x.ParentReplyId != null)
            .GroupBy(x => x.ParentReplyId!)
            .ToDictionary(g => g.Key, g => g.ToList());

        RantReply BuildReply(RantReplyRecord r) => new RantReply
        {
            Id = r.Id,
            UserId = r.UserId,
            Nickname = r.Nickname,
            Content = r.Content,
            ImageUrl = r.ImageUrl,
            ThumbUrl = r.ThumbUrl,
            AudioUrl = r.AudioUrl,
            // 攤平之後這一欄就是引用對象：前端靠它畫「某某：原文」那個引用框
            ParentReplyId = r.ParentReplyId,
            LikeCount = r.LikeCount,
            CreatedAt = r.CreatedAt,
            Replies = []
        };

        // ── 只留兩層：第一層回覆，底下一串攤平的子孫 ──
        //
        // 為什麼不照實巢狀：資料庫那邊沒有任何深度上限（Reply 收到 parentReplyId
        // 就直接寫，不檢查存不存在、是不是同一篇、現在多深），而 System.Text.Json
        // 的預設 MaxDepth 是 64。一則回覆佔兩層，加上 ApiResponse → data 陣列 →
        // RantPost → replies 這三層起手，大約第 31 層回覆就會讓整個公開列表頁
        // 序列化丟例外——GET /api/rants 沒有 [Authorize]，也就是整面牆對所有人掛掉。
        // 線上目前最深七層，離得不遠：前端的「回應」每按一次就深一層，而畫面上
        // 完全看不出來。
        //
        // 攤平不改變畫面。前端本來就把子孫全部 flattenReplies 成單層再渲染
        // （ReplyItem），深度優先——這裡用同樣的順序收集，所以輸出一模一樣，
        // 只是不再把那個深度帶過網路。
        void Collect(RantReplyRecord parent, List<RantReply> into, HashSet<string> placed)
        {
            foreach (var child in byParent.GetValueOrDefault(parent.Id, []))
            {
                if (!placed.Add(child.Id)) continue;   // 資料成環時不會無限下去
                into.Add(BuildReply(child));
                Collect(child, into, placed);
            }
        }

        var placed = new HashSet<string>();
        var domainReplies = new List<RantReply>();

        void Promote(RantReplyRecord r)
        {
            if (!placed.Add(r.Id)) return;
            var node = BuildReply(r);
            Collect(r, node.Replies, placed);
            domainReplies.Add(node);
        }

        // 「第一層」＝沒有父親，或父親不在這份清單裡。後者有兩種來源：父親的作者
        // 被停權／註銷而整則被濾掉，以及 parent_reply_id 指到別篇貼文（寫入端
        // 從來沒驗過）。兩種都讓它自己升上來——那一則的作者沒被處置，沒理由連坐
        // 消失，而消失之後它還算在 replyCount 裡，畫面上就是「顯示 2 則，點開只有 1 則」。
        foreach (var root in allReplies.Where(x => x.ParentReplyId == null || !byId.ContainsKey(x.ParentReplyId)))
        {
            Promote(root);
        }

        // 收尾：成環的那幾則從上面進不來。把它們也擺進去，不然 ReplyCount 會
        // 多於畫面上實際看得到的則數——「顯示 2 則回應，點開只有 1 則」。
        foreach (var stray in allReplies)
        {
            Promote(stray);
        }

        return new RantPost
        {
            Id = record.Id,
            UserId = record.UserId,
            Nickname = record.Nickname,
            Content = record.Content,
            Mode = ParseEnum(record.Mode, RantMode.JUST_SAYING),
            EmotionTags = record.EmotionTags.Select(x => ParseEnum(x, EmotionTag.CALM)).ToList(),
            HashTags = record.HashTags.ToList(),
            // 多圖：優先用 image_data_urls；舊資料只有單圖時回退成單元素清單。
            ImageUrls = record.ImageUrls is { Length: > 0 }
                ? record.ImageUrls.ToList()
                : (string.IsNullOrEmpty(record.ImageUrl) ? [] : [record.ImageUrl]),
            ThumbUrls = record.ThumbUrls.ToList(),
            ImageUrl = record.ImageUrl,
            AudioUrl = record.AudioUrl,
            CreatedAt = record.CreatedAt,
            LikeCount = likeCount,
            ReplyCount = allReplies.Count,
            IsHidden = record.IsHidden,
            ReportCount = record.ReportCount,
            Replies = domainReplies
        };
    }

    public static RantPostRecord ToRecord(this RantPost post)
    {
        return new RantPostRecord
        {
            Id = post.Id,
            UserId = post.UserId,
            Nickname = post.Nickname,
            Content = post.Content,
            Mode = post.Mode.ToString(),
            EmotionTags = post.EmotionTags.Select(x => x.ToString()).ToArray(),
            HashTags = post.HashTags.ToArray(),
            ImageUrls = post.ImageUrls.ToArray(),
            ThumbUrls = post.ThumbUrls.ToArray(),
            ImageUrl = post.ImageUrl,
            AudioUrl = post.AudioUrl,
            IsHidden = post.IsHidden,
            ReportCount = post.ReportCount,
            CreatedAt = post.CreatedAt
        };
    }

    public static SocialTask ToDomain(this SocialTaskRecord record, IEnumerable<TaskParticipantRecord> participants)
    {
        return new SocialTask
        {
            Id = record.Id,
            Title = record.Title,
            Description = record.Description,
            Category = ParseEnum(record.Category, TaskCategory.WALK),
            Duration = record.Duration,
            Difficulty = record.Difficulty,
            ParticipantLimit = record.ParticipantLimit,
            ParticipantUserIds = participants.Select(x => x.UserId).Distinct().ToList(),
            CreatedAt = record.CreatedAt
        };
    }

    public static SocialTaskRecord ToRecord(this SocialTask task)
    {
        return new SocialTaskRecord
        {
            Id = task.Id,
            Title = task.Title,
            Description = task.Description,
            Category = task.Category.ToString(),
            Duration = task.Duration,
            Difficulty = task.Difficulty,
            ParticipantLimit = task.ParticipantLimit,
            CreatedAt = task.CreatedAt
        };
    }

    public static ChatRoom ToDomain(this ChatRoomRecord record, IEnumerable<ChatRoomUserRecord> users)
    {
        return new ChatRoom
        {
            Id = record.Id,
            UserIds = users.Select(x => x.UserId).Distinct().ToList(),
            SourceType = record.SourceType,
            SourceId = record.SourceId,
            CreatedAt = record.CreatedAt,
            ExpiredAt = record.ExpiredAt
        };
    }

    public static ChatMessage ToDomain(this ChatMessageRecord record)
    {
        return new ChatMessage
        {
            Id = record.Id,
            ChatRoomId = record.ChatRoomId,
            SenderId = record.SenderId,
            Content = record.IsRecalled ? "" : record.Content,
            CreatedAt = record.CreatedAt,
            QuotedMessageId = record.QuotedMessageId,
            QuotedSenderName = record.QuotedSenderName,
            QuotedContent = record.QuotedContent,
            IsRecalled = record.IsRecalled
        };
    }

    public static Report ToDomain(this ReportRecord record)
    {
        return new Report
        {
            Id = record.Id,
            TargetType = ParseEnum(record.TargetType, ReportTargetType.RANT_POST),
            TargetId = record.TargetId,
            ReporterId = record.ReporterId,
            ReportedUserId = record.ReportedUserId,
            Category = ParseEnum(record.Category, ReportCategory.OTHER),
            Detail = record.Detail,
            Status = ParseEnum(record.Status, ReportStatus.PENDING),
            Severity = record.Severity,
            ContextSnapshot = record.ContextSnapshot,
            ReviewedBy = record.ReviewedBy,
            ReviewedAt = record.ReviewedAt,
            Resolution = record.Resolution,
            CreatedAt = record.CreatedAt,
            OutcomeMailSent = record.OutcomeMailSent,
            TargetCreatedAt = record.TargetCreatedAt,
            IllegalTakedownAt = record.IllegalTakedownAt,
            LegalHold = record.LegalHold
        };
    }

    public static ReportRecord ToRecord(this Report report)
    {
        return new ReportRecord
        {
            Id = report.Id,
            TargetType = report.TargetType.ToString(),
            TargetId = report.TargetId,
            ReporterId = report.ReporterId,
            ReportedUserId = report.ReportedUserId,
            Category = report.Category.ToString(),
            Detail = report.Detail,
            Status = report.Status.ToString(),
            Severity = report.Severity,
            ContextSnapshot = report.ContextSnapshot,
            ReviewedBy = report.ReviewedBy,
            ReviewedAt = report.ReviewedAt,
            Resolution = report.Resolution,
            CreatedAt = report.CreatedAt,
            TargetCreatedAt = report.TargetCreatedAt,
            IllegalTakedownAt = report.IllegalTakedownAt,
            LegalHold = report.LegalHold
        };
    }

    private static TEnum ParseEnum<TEnum>(string value, TEnum fallback)
        where TEnum : struct
    {
        return Enum.TryParse<TEnum>(value, true, out var parsed) ? parsed : fallback;
    }
}
