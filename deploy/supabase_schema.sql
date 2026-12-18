-- chattop 账号库结构（Supabase / Postgres）
-- 在 Supabase 控制台 → SQL Editor 里整段执行即可。
-- 只存账号与安全事件；聊天记录、通讯录、群关系一律不落库。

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

-- 服务端用 service_role key（只放在 Render 环境变量里），会绕过 RLS。
-- 开 RLS 是为了让 anon key 拿到也读不到东西。
alter table accounts        enable row level security;
alter table devices         enable row level security;
alter table mail_tickets    enable row level security;
alter table security_events enable row level security;
