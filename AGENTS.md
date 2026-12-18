# AGENTS.md — 接手须知

先读 [HANDOFF.md](HANDOFF.md)（架构、约束、测试、发布包刷新）。本文件只列最短路径：

- 环境准备：`./scripts/bootstrap.sh`（恢复 `Tables/`、`dist/` 自包含程序、`data/cert/` 测试证书，并校验 `vendor/SHA256SUMS`）。
- 构建：`dotnet build -c Release`（本容器：`DOTNET_gcServer=0 DOTNET_GCHeapHardLimit=0x40000000 /root/.dotnet/dotnet build -c Release`）。
- 本地运行：`./scripts/run.sh --dev`；生产：设 `WUWA_HOST`、`WUWA_HTTP_BIND=0.0.0.0`、`WUWA_KCP_BIND=0.0.0.0` 后运行 `./dist/linux-arm64/wuwa-server`（生产默认 AES `h5n=2`）。
- 回归：`python3 scripts/security_regression.py`（27 项）、`python3 scripts/encryption_regression.py`（5 项）、`python3 scripts/e2e_stress.py`（端到端+9 路加密并发+重启，13 项）、`python3 scripts/mail_regression.py`（邮件 32 项）、`python3 scripts/quest_regression.py`（主线任务 23 项）、`python3 scripts/test_drop_rewards.py`（掉落奖励审计 40 项）；证据见 `docs/TEST_RESULTS.md`、`docs/E2E_STRESS_REPORT.md`。
- 核心不可回归项见 `HANDOFF.md` §5；审计修复映射见 `docs/SECURITY_FIXES.md`；**功能实现/未实现边界见 `docs/FEATURE_STATUS.md`**。
- 提交前：确认 `git status` 无凭据/临时文件；改动 `src/` 后如更新发布包，按 `HANDOFF.md` §3 刷新 `vendor/` 压缩包与 `SHA256SUMS`。GitHub 凭据只能来自 credential helper，禁止写入仓库或日志。
