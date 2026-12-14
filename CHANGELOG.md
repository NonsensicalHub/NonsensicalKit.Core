# Changelog

All notable changes to this package will be documented in this file.

The format is based on [Keep a Changelog](http://keepachangelog.com/en/1.0.0/)
and this project adheres to [Semantic Versioning](http://semver.org/spec/v2.0.0.html).

## [1.0.9] - 2026-12-01

### Added

- 「包检测」增加「还原 hooksPath」：取消本仓库的 `core.hooksPath`，让 Git 重新使用默认 `.git/hooks`。

### Changed

- Package Manager 本地包检测钩子改为写入 Git 当前使用的钩子目录（默认 `.git/hooks`），在已有 `pre-commit` 中插入带标记的调用，不再设置 `core.hooksPath`，也不再复制整棵钩子树。

### Fixed

- 兼容仅启用新 Input System 的工程：asmdef 同时用程序集名引用 `Unity.InputSystem`，并用 `com.unity.inputsystem` 的 versionDefine（`NSK_INPUT_SYSTEM`）门控相关代码，避免 Player 宏 `ENABLE_INPUT_SYSTEM` 已开但类型编不过。

## [0.9.0] - 2026-04-14

### Added

- 基础功能，具体参考README文档

## [1.0.0] - 2026-04-14

### Removed

- 移除LogicNodeTreeSystem，改为使用DagLogicManager  

## [1.0.1] - 2026-04-15

### Fixed

- 修复DagLogicManager的DagNode的Vector2在序列化错误

## [1.0.2] - 2026-04-16

### Added

- 新增中文字体的示例，之后所有示例使用tmp中文字体时都引用此字体即可

## [1.0.3] - 2026-04-16

### Added

- 公共资产中新增urp设置

### Changed

- 项目备忘录编辑器工具从示例移动至包本体中

### Removed

- 移出冗余的示例（ServiceTemplates、Timer）

## [1.0.4] - 2026-04-20

### Added

- Array4新增Int4调用

### Changed

- 工具类整理

### Fixed

- 修复DagLogicManager返回上一级方法的问题，暂时使用第一个父节点

## [1.0.5] - 2026-04-23

### Added

- InputHub输入系统增加设备数据注入

## [1.0.6] - 2026-04-24

### Added

- 添加SaveService和NonsensicalConsole

## [1.0.8] - 2026-11-20

### Added

- Nonsensical Package Manager：导入 Git 包；「包检测」可将五个 NonsensicalKit 包的本地 `file:` 记录改回 Git 源，改写前备份到 `Library/NonsensicalPackageManager/backup/`（不进 Git）并可恢复；可一键配置 `.githooks` 拦截提交本地包（保留 `.git/hooks` 已有钩子），也可移除检测并恢复默认 `.git/hooks`

### Changed

- UniTask 改为外部程序集依赖。项目 Assets 里已有 UniTask，或自行安装 UniTask 包，都可以。Core 不再声明 `com.cysharp.unitask`，避免 Package Manager 强制再装一份。

## [1.0.7] - 2026-05-07

### Added

- Array4添加等于null判断
- Saveservice支持异步读写
- 添加gui弹出框

### Changed

- 优化NonsensicalConsole

### Fixed

- 修复冲突的聚合器枚举索引
