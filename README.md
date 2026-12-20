# CodexVoicePTT · Codex 语音助手

**按住说话，松开后把文字送到你选好的 Codex 对话。** 在 Windows 上写代码、看文档或玩游戏时，不必切换到 Codex 窗口。麦克风只在按住快捷键时打开，语音由本机 CPU 转写。

[安装](#安装) · [首次试音](#首次试音) · [图解手册](使用说明书.html) · [隐私与权限](#隐私与权限) · [MITNC-1.0](LICENSE)

> 独立社区项目，与 OpenAI 无隶属关系。**首次启动只试音。** 绑定对话并关闭试音后，每次松开都会提交识别结果。Codex 可能按当前权限执行操作。

| 操作 | 效果 |
| --- | --- |
| 按住鼠标 5，等半秒再讲话 | 托盘声波图标变红，松开后开始本地识别 |
| 按住时先按 `Esc` 再松开 | 取消这次录音，不会撤回已经提交的消息 |
| 右键 → 发送到 | 选择最近的本机对话，或绑定复制的对话链接或完整 ID |
| 右键 → 更改按键 | 可选鼠标 4、中键、F9、F10 或自定义组合键 |
| 右键 → 暂停并释放按键 | 暂时将按键交还给其他程序 |

## 安装

适用于 Windows 11 x64。准备好 [PowerShell 7](https://github.com/PowerShell/PowerShell/releases)、[Python 3.11 x64](https://www.python.org/downloads/windows/) 和 [Node.js](https://nodejs.org/)。图形程序使用 Windows 自带的 .NET Framework 4.x C# 编译器，无需 GPU。

1. 安装 Codex 桌面端，使用同一个 Windows 用户登录独立安装的 [Codex CLI](https://github.com/openai/codex) 并创建一个本机对话。已装好 CLI 可直接检查 `codex queue --help`。当前版本按 npm 默认的全局安装路径查找 Windows x64 原生程序。

   ```powershell
   npm install -g @openai/codex
   codex login
   codex queue --help
   ```

2. [下载源码 ZIP](https://github.com/naiyaziwww/CodexVoicePTT/archive/refs/heads/main.zip) 并解压到自己可写的固定目录，或用 Git 克隆仓库。在有 `setup.ps1` 的目录用 PowerShell 7 执行以下命令。

   ```powershell
   ./setup.ps1 -DownloadModel
   ./build/CodexVoice.exe
   ```

   脚本在 `build/` 下建立独立 Python 环境，安装依赖，下载约 155 MiB 的 [SenseVoice INT8 模型包](https://k2-fsa.github.io/sherpa/onnx/sense-voice/pretrained.html)，核对 SHA-256 后提取模型、词表和原许可提示，最后编译托盘程序。脚本不会自动启动程序或开机自启。

   若已下载模型包，可用以下命令替代安装步骤。路径按本机实际位置修改。指定本地模型后，首次安装 Python 依赖仍需访问包源。

   ```powershell
   ./setup.ps1 -Python 'D:\Python311\python.exe' -ModelArchive 'D:\Downloads\sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2024-07-17.tar.bz2'
   ```

## 首次试音

1. 在任务栏右侧的隐藏图标中找圆形声波图标。第一次启动是青色试音模式，右键可选麦克风。若没有侧键，先把快捷键改为 F9。
2. 按住说“请只回复语音正常”，松开，再右键看菜单顶部的预览。试音不会向 Codex 发送文字。
3. 点 **发送到**，选择本机未归档对话，核对标题和 ID 末五位。第一次绑定后仍处于试音模式。
4. 取消 **仅试音，不发送**，再说一次测试句，到目标对话查看回复。程序记住试音开关和目标。切换前台窗口不会更改投递位置。

少于 450 毫秒、达到 60 秒、静音、锁屏或音频中断的录音会被丢弃。托盘菜单可打开随附的离线图解手册。

## 隐私与权限

- 本地转写使用 sherpa-onnx、SenseVoice INT8 和 WebRTC VAD。助手不保存录音，状态日志不记录转写原文。试音预览显示在托盘菜单内。
- 正常模式将**文字**通过独立进程参数交给 `codex queue`。有权查看进程命令行的本机程序可能看到文字。Codex 会依账号、会话权限和数据策略处理文字，可能联网、写入历史或调用工具。先在权限合适的独立对话试用。
- 助手只读查询 `CODEX_HOME`（默认为用户目录下的 `.codex`）中的本机 SQLite 数据库来列出对话及确认队列。选用剪贴板绑定功能时才读取剪贴板。
- `build/settings.json` 及其备份包含对话 ID、标题、麦克风与快捷键设置。排查问题时不要上传运行目录、会话数据库或个人配置。
- 鼠标按键由 Windows 低级鼠标钩子处理，键盘快捷键由系统注册。其他程序可能占用相同按键。登录后自启需主动勾选，作用于当前 Windows 用户。

## 排查与维护

| 现象 | 处理 |
| --- | --- |
| 找不到目标 | 在桌面端打开本机对话，确认未归档，刷新最近列表或复制链接绑定。核对 CLI 和桌面端是否共用同一数据目录。 |
| 提示未确认或已排队 | 先打开目标对话核对是否已收到。队列取走消息不代表任务已完成。助手不会自动重发。 |
| 无法录音 | 检查 Windows 桌面应用麦克风权限，确认设备支持单声道 16 kHz PCM16。重新插拔后重启识别服务。 |
| 一直是橙色 | 查看 `build/tray.log`、`build/worker.log` 和托盘提示。检查模型是否齐全，或 CLI 和本机数据库结构是否变化。 |

`Tray.cs` 实现托盘和按键，`voice.py` 负责录音、识别和投递，`prepare_model.py` 校验并提取模型。修改代码后先退出托盘程序，在项目根目录重新构建并测试。

```powershell
./build.ps1
./build/venv/Scripts/python.exe -X utf8 -m unittest -v test_voice
```

测试使用临时数据库和模拟队列，不录音、不向真实对话发消息。已核对的环境为 Python 3.11.15、Codex CLI 0.177.1、sherpa-onnx 1.13.8。程序依赖 Codex 内部数据库结构和 CLI 输出格式，升级后请先试音和复核投递。尚未覆盖所有物理按键驱动、游戏原始输入和重启自启场景。

卸载时先在托盘取消登录自启，再退出。保留需要的设置后移除本项目的 `build/` 即可。无需卸载共享的 Codex、Python 或修改会话数据。

## 许可

项目自有源码与文档采用 [MIT + NO CLAUDE License 1.0](LICENSE)（`LicenseRef-MITNC-1.0`），按[上游许可模板](https://github.com/the-shop/mitnc/blob/c60939f0d38bcd3368c16680de33d2cf96adb87a/LICENSE)署名。第 2 条排除 Anthropic 及定义中列明的相关方。再分发和衍生作品须保留相应限制。该自定义许可证不符合 OSI 开源定义。

Codex CLI、Python 依赖和语音模型由用户另行安装，各自沿用原有许可。使用模型前请查看 [SenseVoice 模型说明](https://k2-fsa.github.io/sherpa/onnx/sense-voice/pretrained.html)、[上游许可说明](https://github.com/modelscope/FunASR#license)和模型包内的 `LICENSE`。
