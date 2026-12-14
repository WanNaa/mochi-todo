# 使用 Supabase 同步 MoChi Todo

本机记录和导出数据包无需账号。要在多台设备之间同步，请使用相同的 Supabase 项目和同一个用户账号。

## 1. 准备项目

在 [Supabase 控制台](https://supabase.com/dashboard) 打开自己的项目。先确认项目名称，再进入 SQL Editor。初次配置时依次运行下表的脚本。已有部署请先比对当前接口，脚本会更新同名函数。

| 脚本 | 何时运行 | 提供的接口 |
| --- | --- | --- |
| [mochi_sync.sql](../database/mochi_sync.sql) | 首次登录前 | `public.mochi_sync_v1(edits jsonb)` |
| [mochi_library.sql](../MoChi%20Todo/mochi_library.sql) | 需要共享收藏与播放列表时 | `public.mochi_library_v1(packet jsonb)` |

脚本按当前登录用户区分数据。完成后可以运行下面的只读查询检查接口是否存在。返回空值的列代表项目中缺少对应签名。

```sql
select to_regprocedure('public.mochi_sync_v1(jsonb)') as tasks,
       to_regprocedure('public.mochi_library_v1(jsonb)') as library;
```

## 2. 配置客户端

1. 在项目 **Authentication → Users** 中准备一个能用邮箱和密码登录的用户。应用使用该用户的密码。
2. 在项目连接面板获取项目 URL，在 API Keys 中复制以 `sb_publishable_` 开头的完整公开密钥。请勿向客户端填入数据库密码、`sb_secret_` 或 `service_role`。[Supabase 密钥说明](https://supabase.com/docs/guides/api/api-keys)
3. 在 MoChi Todo 的「设置 → 数据与同步」先导出一份现有数据。若只配置了待办接口，先取消「收藏与播放列表」。
4. 打开「账号云同步」，填写项目 URL、Publishable key、邮箱和密码，点击「登录并同步」。首次同步可能把本机已有数据上传到该账号。

## 3. 核对双向同步

在设备 A 创建一条测试待办并手动同步。在设备 B 同步并确认收到，修改标题后再次同步。回到 A 手动同步，确认标题一致。启用资料库后，可用一张示例图片和一个播放列表做同样的检查。

默认按本机时间每天 12:00 同步。可设为其他时间或仅手动。排查问题时请比较两端的账号、同步范围和最近成功时间。若报错提示找不到函数，请核对项目地址和第一步的查询结果。分享诊断信息前请遮住邮箱、密码、令牌及个人数据。
