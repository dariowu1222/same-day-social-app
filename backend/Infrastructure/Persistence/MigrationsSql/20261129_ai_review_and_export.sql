-- AI 月回顧的同意紀錄、原始資料匯出
--
-- 狀態：草稿，還沒在任何資料庫執行。在 feature/paid-options 分支開發，現在只跑在本機。
-- 要上線時在 Supabase SQL 編輯器執行：
-- https://supabase.com/dashboard/project/uqacfftvowhehvkyafep/sql/new
--
-- AI 月回顧的成品本身存在 review_artifacts（kind = AI_MONTH），見 20261129_review_artifacts.sql。

-- 同意紀錄只增不改：每次開啟或關閉都是新的一列，目前狀態＝最新那一列。
-- 要能回答「這個人什麼時候同意把內容交給第三方 AI、什麼時候撤回」。
create table if not exists ai_review_consents (
    id       varchar(64) primary key,
    user_id  varchar(64) not null references users(id) on delete cascade,
    action   varchar(16) not null,   -- GRANTED / REVOKED
    at       timestamptz not null default now()
);
create index if not exists ix_ai_review_consents_user_at on ai_review_consents (user_id, at);

-- 匯出：整理好的 JSON 放在 payload，過期後不再提供下載
create table if not exists data_exports (
    id          varchar(64) primary key,
    user_id     varchar(64) not null references users(id) on delete cascade,
    status      varchar(16) not null,   -- preparing / ready / failed
    payload     text,
    created_at  timestamptz not null default now(),
    expires_at  timestamptz not null
);
create index if not exists ix_data_exports_user_created on data_exports (user_id, created_at);
