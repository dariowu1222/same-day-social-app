-- 外觀：每個人目前套用的主題、螢火蟲、聊天背景、樹洞分身造型
--
-- 狀態：草稿，還沒在任何資料庫執行。在 feature/paid-options 分支開發，現在只跑在本機。
-- 要上線時在 Supabase SQL 編輯器執行：
-- https://supabase.com/dashboard/project/uqacfftvowhehvkyafep/sql/new
--
-- 「擁有」不在這張表：買過什麼看 purchases。這裡只記「現在用哪一款」，沒有列就是預設款。

create table if not exists user_appearance (
    id          varchar(64) primary key,
    user_id     varchar(64) not null references users(id) on delete cascade,
    type        varchar(16) not null,   -- theme / firefly / chat_bg / avatar_style
    item_id     varchar(64) not null,
    updated_at  timestamptz not null default now()
);
create unique index if not exists ix_user_appearance_user_type on user_appearance (user_id, type);
