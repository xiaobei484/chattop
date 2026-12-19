-- chattop 账号库结构（Supabase / Postgres）
-- 在 Supabase 控制台 → SQL Editor 里整段执行即可。
-- 账号、安全事件、以及"客户端加密后的"聊天记录备份；服务端拿不到明文。

create table if not exists accounts (
  user_id       text primary key,
  email         text not null,
  status        text not null default 'pending',
  token_version int  not null default 1,
  data          jsonb not null,
  created_at    timestamptz not null default now()
);
create unique index if not exists accounts_email_key on accounts (email);

create table if not exists devices (
  id      text primary key,
  user_id text not null,
  data    jsonb not null
);
create index if not exists devices_user_idx on devices (user_id);

create table if not exists mail_tickets (
  id         text primary key,
  user_id    text not null,
  purpose    text not null,
  consumed   boolean not null default false,
  expires_at timestamptz not null,
  data       jsonb not null
);
create index if not exists tickets_user_idx on mail_tickets (user_id);

create table if not exists security_events (
  id         text primary key,
  user_id    text not null,
  created_at timestamptz not null default now(),
  data       jsonb not null
);
create index if not exists events_user_idx on security_events (user_id, created_at desc);

-- 聊天记录云端备份：一行一个会话，存的是客户端加密后的密文
create table if not exists conversation_blobs (
  id         text primary key,
  user_id    text not null,
  conv_key   text not null,
  updated_at timestamptz not null,
  data       jsonb not null
);
create unique index if not exists blobs_user_key on conversation_blobs (user_id, conv_key);

-- 好友分享（空间）：一行一条动态。
-- audience 是「可见范围」，存发布那一刻客户端通讯录里的好友账号（含作者自己），
-- 服务端不维护好友关系，读的时候只放行 author=我 或 audience 含我。
create table if not exists space_posts (
  id         text primary key,
  author     text not null,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  audience   text[] not null default '{}',
  data       jsonb not null
);
create index if not exists posts_created_idx  on space_posts (created_at desc);
create index if not exists posts_audience_idx on space_posts using gin (audience);

-- 离线暂存：对方不在线时，服务端把这一条原始帧原样存下来（最大 7 天），
-- 下次该用户连上来立刻投递并删除。聊天正文本来就走加密长连接，这里不去解它。
create table if not exists offline_messages (
  id         text primary key,
  user_id    text not null,
  created_at timestamptz not null default now(),
  data       jsonb not null
);
create index if not exists offline_user_idx on offline_messages (user_id, created_at);

-- 服务端用 service_role key（只放在 Render 环境变量里），会绕过 RLS。
-- 开 RLS 是为了让 anon key 拿到也读不到东西。
alter table accounts           enable row level security;
alter table devices            enable row level security;
alter table mail_tickets       enable row level security;
alter table security_events    enable row level security;
alter table conversation_blobs enable row level security;
alter table space_posts        enable row level security;
alter table offline_messages   enable row level security;

-- 密钥可从旧版本（1.0.0）直接再跑一遍这段，不会影响已有数据。
