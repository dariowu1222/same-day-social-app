-- 樹洞：謝謝這則回應、收藏回應、收起「這篇有 N 個人回應了你」
--
-- 狀態：草稿，還沒在任何資料庫執行。在 feature/paid-options 分支開發，現在只跑在本機。
-- 要上線時在 Supabase SQL 編輯器執行：
-- https://supabase.com/dashboard/project/uqacfftvowhehvkyafep/sql/new
-- 付費功能（含這組免費功能）關閉時沒有程式碰這三張表，合併回 main 不需要先建表。
--
-- 外鍵跟著回應走（on delete cascade）：回應 30 天保留期滿被清掉時，
-- 它收到的感謝、被收藏的紀錄一起消失，不會留下指向不存在內容的參照。
-- 收藏刻意只存參照、不複製內容，否則作者收回、後台下架、30 天清除都會失效。

create table if not exists rant_reply_thanks (
    id               varchar(64) primary key,
    rant_post_id     varchar(64) not null references rant_posts(id) on delete cascade,
    rant_reply_id    varchar(64) not null references rant_replies(id) on delete cascade,
    thanker_id       varchar(64) not null,   -- 發文者
    reply_author_id  varchar(64) not null,   -- 收到感謝的人
    preset_id        varchar(32) not null,   -- 只存預設文案代號，沒有自由文字
    created_at       timestamptz not null default now()
);
create unique index if not exists ix_rant_reply_thanks_reply on rant_reply_thanks (rant_reply_id);
create index if not exists ix_rant_reply_thanks_author on rant_reply_thanks (reply_author_id);

create table if not exists rant_reply_bookmarks (
    id               varchar(64) primary key,
    user_id          varchar(64) not null references users(id) on delete cascade,
    rant_post_id     varchar(64) not null references rant_posts(id) on delete cascade,
    rant_reply_id    varchar(64) not null references rant_replies(id) on delete cascade,
    reply_author_id  varchar(64) not null,
    created_at       timestamptz not null default now()
);
create unique index if not exists ix_rant_reply_bookmarks_user_reply on rant_reply_bookmarks (user_id, rant_reply_id);
create index if not exists ix_rant_reply_bookmarks_author on rant_reply_bookmarks (reply_author_id);

create table if not exists rant_card_dismissals (
    id            varchar(64) primary key,
    user_id       varchar(64) not null references users(id) on delete cascade,
    rant_post_id  varchar(64) not null references rant_posts(id) on delete cascade,
    created_at    timestamptz not null default now()
);
create unique index if not exists ix_rant_card_dismissals_user_post on rant_card_dismissals (user_id, rant_post_id);
