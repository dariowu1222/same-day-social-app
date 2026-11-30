-- 付費功能：購買紀錄
--
-- 狀態：草稿，還沒在任何資料庫執行。付費功能在 feature/paid-options 分支開發，
-- 現在用假金流跑在本機（檔案儲存或本機資料庫），不碰正式 Supabase。
-- 等決定上線、要接 Google Play Billing 時，才在 Supabase SQL 編輯器執行這支：
-- https://supabase.com/dashboard/project/uqacfftvowhehvkyafep/sql/new
--
-- 付費功能關閉時沒有任何程式讀寫這張表，所以分支合併回 main 不需要先建表。
--
-- 為什麼不能只靠 users.membership_tier：同一張購買憑證不能開通兩次（purchase_token 唯一）、
-- Google 退款時要找到是哪一筆、早期訂閱者鎖價要知道當時價格（price_twd）、對帳要有訂單編號。

create table if not exists purchases (
    id              varchar(64)  primary key,
    -- 刻意不設外鍵、不跟著帳號刪：交易紀錄可能有法定保存期限，而「刪除帳號要刪到什麼程度」
    -- 還在等決定（見 PROJECT 待辦）。定案後再決定這裡是保留、去識別化還是刪除。
    user_id         varchar(64)  not null,
    product_id      varchar(64)  not null,
    purchase_token  varchar(512) not null,
    order_id        varchar(128),
    kind            varchar(16)  not null,   -- SUBSCRIPTION / ONE_TIME
    status          varchar(16)  not null,   -- PENDING / ACTIVE / CANCELLED / GRACE / REFUNDED
    price_twd       integer      not null default 0,
    is_trial        boolean      not null default false,
    auto_renew      boolean      not null default false,
    starts_at       timestamptz  not null,
    expires_at      timestamptz,             -- 單次購買是 null（永久擁有）
    price_locked    boolean      not null default false, -- 開賣 90 天內開始的訂閱，不中斷就維持原價
    grace_until     timestamptz,             -- 續訂扣款失敗後的寬限期結束時間
    trial_reminder_sent_at timestamptz,      -- 試用即將結束的站內通知送出時間，送過就不再送
    created_at      timestamptz  not null default now(),
    updated_at      timestamptz  not null default now()
);

create unique index if not exists ix_purchases_purchase_token on purchases (purchase_token);
create index if not exists ix_purchases_user_id on purchases (user_id);
