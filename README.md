# Windows 多点连点器

[下载 Windows 完整包（v1.0.0）](./AutoClicker-windows-v1.0.0.zip)

解压发行包，双击 `AutoClicker.exe` 即可打开。适用于 Windows 10 和 Windows 11，需要 .NET Framework 4.8 或 4.8.1。

## 使用方法

1. 点「添加点位」，把屏幕上的编号圆点拖到目标位置。也可直接编辑表格里的 X、Y 坐标。
2. 用「上移」「下移」调整执行顺序。每个点位可以单独选左键或右键。长按填 `0` 就是普通点击，填 `1000` 会按住 1 秒。「等待」是松开按键后到下一点之间的毫秒数。
3. 点「开始」或按 `F6` 执行。运行时窗口和圆点会暂时隐藏。再按 `F6` 暂停或继续，按 `F7` 停止并重置到第一个点。快捷键被占用时，界面会显示可用的替代组合。
4. 默认循环执行。取消勾选「循环」即可只执行一轮。
5. 用「保存配置」将点位、顺序、长按、等待和循环设置保存为 JSON，下次用「打开配置」恢复。如果调整过显示器位置，可重新拖动点位校准坐标。

## 从源码构建

在仓库目录用 Windows PowerShell 运行下面这条命令。程序会生成在 `dist/AutoClicker.exe`。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

构建脚本使用 Windows 上的 .NET Framework C# 编译器。源码位于 `src/`，没有第三方依赖。
