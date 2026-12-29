namespace SameDaySocialApp.Application.Services;

/// <summary>
/// 給「之後會被拿來當翻頁位置」的資料發時間：每次給的都跟前一次不同，而且一定比較晚。
///
/// 為什麼需要：樹洞牆往下翻頁時只記「上一頁最後一篇的時間」，下一頁拿比它早的
/// （RantService.GetPublicPosts）。兩篇貼文的時間如果一模一樣，又剛好一篇落在頁尾、
/// 一篇落在下一頁的開頭，後面那篇就永遠翻不到——貼文還在，只是列不出來。
/// 壓力測試時十個人同一瞬間一共發了五百篇，出現十二組時間完全相同的貼文，
/// 照 App 一頁二十篇翻到底會少兩篇。
///
/// 為什麼不是把翻頁位置改成「時間加上 id」：已經上架的 App 只會把時間送回來。
/// 也不能靠一頁多給或少給幾篇來避開——App 把「這一頁沒滿」當成「到底了」，
/// 就不會再往下載。讓時間本身不重複，新舊 App 都不用動。
///
/// 取到微秒：資料庫的時間欄位只存到微秒，比它細的部分寫進去就沒了，
/// 只差 0.1 微秒的兩個時間存進去會變成同一個。
///
/// 只保證同一個行程裡不重複。後端目前只跑一台；哪天擴成多台，兩台之間仍可能
/// 發出同一個時間，到時候翻頁位置就得改成時間加 id。
/// </summary>
public static class UniqueInstant
{
    private const long TicksPerMicrosecond = 10;

    private static long last;

    public static DateTimeOffset Next() => Next(DateTimeOffset.UtcNow);

    /// <summary>「現在」由呼叫的人給——測試要能把時間釘在同一個點上。</summary>
    internal static DateTimeOffset Next(DateTimeOffset now)
    {
        var candidate = now.UtcTicks - now.UtcTicks % TicksPerMicrosecond;
        while (true)
        {
            var previous = Interlocked.Read(ref last);
            var next = candidate > previous ? candidate : previous + TicksPerMicrosecond;
            if (Interlocked.CompareExchange(ref last, next, previous) == previous)
            {
                return new DateTimeOffset(next, TimeSpan.Zero);
            }
        }
    }
}
