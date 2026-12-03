-- 檢舉保存期限（法律顧問 2026-12-03 確認）
-- 先在 Supabase SQL editor 跑這支，再部署後端；順序反了，送出檢舉的 INSERT 會失敗
--
-- target_created_at   被檢舉內容的發文時間（檢舉送出當下記下）
-- illegal_takedown_at 審核時勾了「違法性內容下架」的時間，從這天起保存至少 180 天
-- legal_hold          保存中（警方或檢調調資料），開著就不清，要人工關掉

alter table reports add column if not exists target_created_at timestamptz;
alter table reports add column if not exists illegal_takedown_at timestamptz;
alter table reports add column if not exists legal_hold boolean not null default false;

-- 舊資料：保守起見，已經成立的性相關檢舉先視為違法性內容下架，從處理那天起算（之後可在後台取消勾選）
update reports
   set illegal_takedown_at = reviewed_at
 where status = 'RESOLVED'
   and category = 'SEXUAL'
   and reviewed_at is not null
   and illegal_takedown_at is null;
