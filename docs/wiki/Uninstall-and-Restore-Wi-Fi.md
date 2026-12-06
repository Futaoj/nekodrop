# 卸载与恢复 Windows Wi-Fi

简体中文 · [English](Uninstall-and-Restore-Wi-Fi-en)

把网卡还给 Windows 有三种程度，从轻到重：

| 想做什么 | 怎么做 | nekodrop 还在吗 |
|---|---|---|
| 暂时用回 Windows 的 Wi-Fi | 托盘 → **联网方式** → **暂停 AirDrop**（或 **传文件时临时接管网卡**） | 在，随时切回来 |
| 出问题了，强制把网卡还给 Windows | 开始菜单 → **nekodrop - restore Windows Wi-Fi** | 在，但服务被关掉了 |
| 彻底删除 nekodrop | Windows 设置 → 应用 → nekodrop → 卸载 | 不在了 |

## 暂停 AirDrop（最轻）

托盘 → **联网方式** → **暂停 AirDrop**。网卡交还给原厂驱动，Windows 自己重新连 Wi-Fi，附近设备看不到你。想再用时切回来即可。

## 一键还原：nekodrop - restore Windows Wi-Fi

适合这些情况：没网了、Wi-Fi 图标一直回不来、nekodrop 卡住或崩溃、radio 启动失败，或者你只是想马上回到“没装 nekodrop”的状态。

**怎么运行**：开始菜单 → **nekodrop - restore Windows Wi-Fi**（会请求管理员权限）。也可以双击 `C:\Program Files\nekodrop` 里的 `restore.cmd`。

**它会做什么**（不管 nekodrop 把网卡留在什么状态）：

1. 停掉 nekodrop，并把后台服务设为不自动启动（否则服务会再次接管网卡）；
2. 让网卡重新使用厂商原来的驱动（Intel / MediaTek / Realtek）；
3. 从驱动库里删掉 nekodrop 的驱动包；
4. 把 Windows 丢失的已保存 Wi-Fi 网络从 nekodrop 的备份里加回去；
5. 关掉 nekodrop 虚拟网卡，确保 Windows 的 WLAN 服务在运行。

**需要知道的**：

- 它是独立脚本，**即使 nekodrop 的安装目录损坏了也能运行**，在 Windows 安全模式下也能用（[#72](https://github.com/zheznanohana/nekodrop/issues/72)）。
- 它**不会卸载 nekodrop**。想再用时，先重新运行安装程序，再在 Windows「服务」中把 **nekodrop AirDrop** 的启动类型改为「自动」并启动。
- 日志在 `C:\ProgramData\nekodrop\restore.log`。

**还原后 Wi-Fi 还是没有？** 先重启一次电脑。如果仍然没有，可能是电脑上找不到厂商原来的驱动包，请从电脑厂商官网或 Windows 更新重新安装无线网卡驱动（Intel 网卡也可以从 intel.com 下载）。然后带上 `restore.log` 和 [诊断报告](Diagnostics-and-Feedback) 提 issue。

## 卸载

在 **Windows 设置 → 应用 → nekodrop → 卸载**，或运行安装目录里的 `uninstall.ps1`。

卸载会**先把网卡还给厂商驱动**，然后删除：后台服务、驱动包、证书信任、防火墙规则、nekodrop 虚拟网卡、设置和程序文件。

- **你收到的文件不会被删除**，还在原来保存的位置（默认 `下载\nekodrop`）。
- 某一步失败不会中断其他步骤，失败的步骤会记在 `%ProgramData%\nekodrop-uninstall.log`。
- 卸载后 Windows 自带的 Wi-Fi 恢复正常。

## 常见疑问

**还原或卸载后要重新输入 Wi-Fi 密码？** 一般不用。早期版本里 Windows 有时拒收恢复回去的密码，已经修复（[#157](https://github.com/zheznanohana/nekodrop/issues/157)）。企业 / 校园网（802.1X）的账号密码从 v2.7.12 起也会保留（[#334](https://github.com/zheznanohana/nekodrop/issues/334)）。

**还原会不会把网卡弄坏？** 不会。nekodrop 只是更换网卡使用的驱动；还原就是把驱动换回去。

**重新安装会怎样？** 安装程序会重新安装驱动。恢复脚本禁用的服务需要在 Windows「服务」中重新启用并启动。
