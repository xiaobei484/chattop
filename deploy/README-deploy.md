# 服务端部署与重建

线上容器：`chattop-25ff9` (SnapDeploy 免费版)
地址：https://chattop-25ff9.containers.snapdeploy.app

## 重建步骤
1. SnapDeploy 容器设置里保持 `Auto Deploy on Push` 勾选，Deploy Branch = main。
2. 往 main 推任何提交即触发重新构建部署（该容器不从 src 构建客户端，只跑 server）。
3. 部署完成约 3 分钟，访问 `/api/health` 返回 `{"ok":true,...}` 即正常。

## 数据库
`offline_messages` 等表在 `deploy/supabase_schema.sql`，需在 Supabase SQL Editor 执行。

## 环境变量
仅 `SUPABASE_URL`、`SUPABASE_SERVICE_KEY`（可选 `PORT`），服务监听 0.0.0.0:10000。
