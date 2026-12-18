# 歌词页收起动画回归检查

[项目首页](../README.md) · [查看 MainPage 实现](../HyPlayer/MainPage.xaml.cs)

## 问题与修复

曾观察到桌面窗口管理器（DWM）在 `dwmcore!CVisual::GetWorldTransform` 抛出 `0x8000FFFF`。调用栈包含 `CCachedVisualImage::Snapshot` 和 `CComposition::PerformQueuedRenderSnapshots`。关闭歌词页展开和收起动画后，问题不再复现。

当前实现保留了 Connected Animation。收起时由 `MainPage` 管理这一批动画，等已启动的动画结束后再卸载来源页。启动失败、过渡中断或等待超时时，先取消未结束的动画。每次过渡使用独立版本号，避免旧回调卸载刚刚重新打开的页面。

## 实机检查

启动本次构建的应用，开启「展开/收缩『歌词页面』动画」。在 PowerShell 中执行 `$start = Get-Date`，保留该窗口以便稍后查询日志。

| 操作 | 预期结果 |
| --- | --- |
| 用曾复现问题的曲目和背景，连续展开、收起歌词页至少 10 次 | 封面和标题动画正常，收起后底部播放栏可用，音频持续播放 |
| 在窗口和全屏模式下分别测试，滚动预览歌词时按 Esc，再收起并重新展开 | Esc 退出滚动预览，重新展开时页面无残留偏移 |
| 收起后立即重新展开，等待上一轮动画结束 | 新页面保持可见，之后仍能正常关闭 |
| 收起过程中最小化窗口，再恢复 | 页面正常卸载，鼠标和键盘输入正常 |
| 缩小窗口直到部分动画目标不可见，再关闭动画重复测试 | 两种情况下都能完成收起 |

## 检查事件日志

在刚才的 PowerShell 窗口中查询测试期间的应用程序错误。

```powershell
Get-WinEvent -FilterHashtable @{
    LogName = 'Application'
    Id = 1000
    StartTime = $start
} -ErrorAction SilentlyContinue |
    Where-Object Message -Match '(dwm|HyPlayer)\.exe' |
    Select-Object TimeCreated, Message
```

通过条件为没有新增的相关崩溃事件，任务栏响应正常，桌面没有重启。构建成功后仍需执行上述实机检查。
