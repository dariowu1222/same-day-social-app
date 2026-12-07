-- 刪除帳號：30 天寬限期與到期真刪
-- 先在 Supabase SQL editor 跑這支，再部署後端；順序反了，讀 users 的查詢會失敗
--
-- deletion_requested_at  本人申請刪除的時間；有值而且還沒到 purge_after，登入時可以復原
-- purge_after            到期日，排程（/api/maintenance/purge-deleted-accounts）過了這天才真的刪
-- purged_at              真的刪完的時間；這一列只剩「已離開的使用者」的殼，留著讓舊對話與檢舉紀錄指得到

alter table users add column if not exists deletion_requested_at timestamptz;
alter table users add column if not exists purge_after timestamptz;
alter table users add column if not exists purged_at timestamptz;

create index if not exists ix_users_purge_after on users (purge_after) where purge_after is not null;
