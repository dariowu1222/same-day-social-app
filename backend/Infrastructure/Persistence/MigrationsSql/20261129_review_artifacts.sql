-- 回顧成品：每月心情卡、年度回顧冊（之後 AI 月回顧也放這裡）
--
-- 狀態：草稿，還沒在任何資料庫執行。在 feature/paid-options 分支開發，現在只跑在本機。
-- 要上線時在 Supabase SQL 編輯器執行：
-- https://supabase.com/dashboard/project/uqacfftvowhehvkyafep/sql/new
--
-- 為什麼要存：Plus 到期或取消後，已經產生的成品要照樣看得到、可以匯出，只是不再產生新的。
-- 已經結束的月份（年份）在 Plus 使用者第一次打開時存下來，之後一律讀這一份；進行中的不存。
-- 帳號刪除時跟著刪（這是本人的資料，不是交易紀錄）。

create table if not exists review_artifacts (
    id          varchar(64) primary key,
    user_id     varchar(64) not null references users(id) on delete cascade,
    kind        varchar(16) not null,   -- MONTH / YEAR
    period      varchar(16) not null,   -- 2026-11 / 2026
    payload     text        not null,   -- 產生當下的內容（JSON），之後不再改
    created_at  timestamptz not null default now()
);
create unique index if not exists ix_review_artifacts_user_kind_period on review_artifacts (user_id, kind, period);
