---
doc_type: roadmap
slug: session-file-operations
status: completed
created: 2026-11-29
last_reviewed: 2026-11-29
tags: [ssh, files]
related_requirements: []
related_architecture: [ARCHITECTURE]
---

# 当前多跳终端文件操作

## 目标与边界

一次完成用户已授权的当前会话上传、目录传输、输出保存、sudo、tmux/screen、续传及落点展示。无需直连 C、额外 SSH 凭据或 C 联网；高级能力需要 Python 3 标准库，已有 sz/rz 保留互操作。任意堡垒机过滤与未知多层复用器不承诺。

## 模块与接口契约

Terminal/Transfer 的 SessionFileTransfer 独占当前通道，提供 LaunchCommand、Feed、RunAsync、Cancel；请求包含操作、源/目标路径、提权/续传选项，进度包含字节数、文件和实际远端上下文。TerminalSession 管与 ZMODEM 互斥，UI 管输入与确认。启动/握手后使用随机 nonce 帧，文件长度是 64 位、逐文件 SHA-256 校验和临时文件提交。细节由变更包统一维护。

## 子能力及顺序

1. 当前会话上传下载最小闭环。
2. 目录、命令输出、sudo、复用器、续传和实际落点。
3. 标准 rz 兼容、UI 和整体验收。

以上共用一个传输生命周期和一个变更包，按有依赖的执行步骤验收，items.yaml 记录交付状态。

## 观察项

不重构独立 SFTP、不改变 shell 普通键位。Python 历史版本及未知中间终端代理不得以单平台测试推断全部兼容。

## 授权与变更日志

2026-11-29：用户授权按推荐默认值全部实现且验证，不需再次询问。

2026-11-29：f4f0b12 的 GitHub Actions 46266936813、AppVeyor 0.1.592 均通过，全部子能力已实现验收；真实 SSH 与 Windows 矩阵证据见变更包。
