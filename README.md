# Windows 空间管理器

**一个应用到底占了几块盘？一款游戏有多大，又玩了多久？** 用一张可点击的空间地图，看清 Windows 电脑上的应用、游戏、工程和文件。

[**下载 Windows 安装版**](https://github.com/Yhmx6/windows-space-manager/releases/download/v1.2.0/SpaceManager-1.2.0-win10-x64-setup.exe)　·　[**下载便携版**](https://github.com/Yhmx6/windows-space-manager/releases/download/v1.2.0/SpaceManager-1.2.0-win10-x64-portable.zip)　·　[**浏览界面**](https://yhmx6.github.io/windows-space-manager/)　·　[使用指南](Docs/使用指南.md)　·　[版本与校验](https://github.com/Yhmx6/windows-space-manager/releases/tag/v1.2.0)

[![Windows 空间管理器应用地图，显示微信、DaVinci Resolve、Visual Studio、Chrome、Photoshop、Steam 等应用以及跨盘合计](Docs/images/apps-auto.webp)](https://yhmx6.github.io/windows-space-manager/#apps-auto)

> 图中是 v1.2.0 桌面程序的实际界面。示例电脑有三块磁盘、37 个应用和 17 款游戏。产品名称和图标来自真实软件，容量、路径、时间和操作记录均为模拟数据。图片中的占用不代表软件的官方安装要求。[查看样本与图标来源](Docs/预览说明.md)

## 先看看游戏装在哪儿

示例中的 D 盘用于游戏和软件，剩下 **58.63 GiB**。切到“全部磁盘 → 游戏”，可以一起看《黑神话：悟空》《博德之门 3》《艾尔登法环》和《赛博朋克 2077》。切回 D 盘，地图就只计算留在 D 盘上的部分。

[![深色游戏地图，17 款常见 PC 游戏按占用大小排列，右侧单独显示可用空间](Docs/images/games-dark.webp)](https://yhmx6.github.io/windows-space-manager/#games-dark)

| 只看 D 盘上的游戏 | 查看累计前台时间 |
| --- | --- |
| [![D 盘游戏分布](Docs/images/drive-d-games.webp)](Docs/images/drive-d-games.webp) | [![游戏使用统计](Docs/images/usage-games.webp)](Docs/images/usage-games.webp) |

系统有可靠记录时，“应用管理”和“使用统计”共用同一批 Windows 累计前台时间。切盘只改变容量范围。前台时间可能包含空闲，程序不会额外启动计时监听。

## 53 GiB 的达芬奇，程序本体只占 6 GiB

这台示例电脑把 DaVinci Resolve 装在 C 盘，把渲染缓存放在 E 盘。点击方块能看到两处分别占了 **6.20 GiB** 和 **46.85 GiB**。只看 E 盘时，C 盘的程序目录仍可查阅，合计只包含当前盘。

| 全部磁盘 · 53.05 GiB | 只看 E 盘 · 46.85 GiB |
| --- | --- |
| [![DaVinci Resolve 跨盘占用和所在目录](Docs/images/resolve-all.webp)](Docs/images/resolve-all.webp) | [![E 盘缓存和未计入本盘的 C 盘本体](Docs/images/resolve-one.webp)](Docs/images/resolve-one.webp) |

同样的方式也能用来核对[微信程序和聊天资料](Docs/images/wechat-all.webp)，或从[应用管理](Docs/images/manage.webp)按占用排序。程序只展示已核实的位置和计量结果，不会自动清理文件。

## 翻页，也可以全展开

默认按窗口大小自动排布。想看更大的方块就选“标准”。多页时点“全展开”，放得下就一屏显示，放不下就上下滚动。点“收起”回到之前看的位置。

| 小窗口 · 有文字的翻页按钮 | 全展开 · 同一组 37 个应用 |
| --- | --- |
| [![窄窗分页、页码与可用方向](Docs/images/apps-narrow.webp)](Docs/images/apps-narrow.webp) | [![应用全展开](Docs/images/apps-expanded.webp)](Docs/images/apps-expanded.webp) |

## Windows 系统与其他已用

[![空间概览区分游戏、媒体、项目、应用、文档、下载、备份归档、Windows 系统、其他已用和可用空间](Docs/images/overview.webp)](https://yhmx6.github.io/windows-space-manager/#overview)

- **Windows 系统**单独显示系统文件和已核实的预留空间，只读且不重复计量。
- **已找到，尚未分类**的文件有名称和位置，大小已经计入。可以查看文件，核对它属于哪个项目。
- **还没查明来源的空间**暂时无法对应到具体文件。可以[再做一次只读核对](Docs/images/balance.webp)。这个数字不代表能腾出多少空间。

## 把分散的工程放在一起

[合集](Docs/images/show-collections.webp)可以保存分布在不同盘的文件引用。[关联画板](Docs/images/show-board.webp)能查看工程、素材、代理文件和成片的联系。实际移动前可先看目标盘余量、重名冲突和可能受影响的路径。Steam 游戏和受支持的商店应用交给官方工具执行迁移。

[![剪辑工程关联画板，跨盘显示原片、成片和代理文件](Docs/images/show-board.webp)](Docs/images/show-board.webp)

## 安装与首次使用

1. 适用环境为 Windows 10 22H2 x64、.NET Framework 4.8。程序和安装包未签名，可在 [Releases](https://github.com/Yhmx6/windows-space-manager/releases/tag/v1.2.0) 下载 SHA-256 清单。
2. 便携版需要完整解压到可写目录，保留 <code>portable.mode</code>，运行 <code>SpaceManager.exe</code>。同一账户只运行一个实例，切换前请先从托盘退出。
3. 选择本机 NTFS 磁盘并开始扫描。首次索引可取消。主页用 F5 更新，F1 打开离线使用说明。
4. 安装版数据存放在 <code>%LOCALAPPDATA%\YHMX\SpaceManager</code>，便携版使用程序目录下的 <code>Data</code>。升级前请退出程序并备份完整数据目录。

本机索引和图标识别不需要模型。可选的模型服务默认关闭，发送摘要前会显示预览并要求确认。请勿在公开问题中附上个人数据库、密钥或未脱敏路径。

[从源码构建](Docs/开发说明.md)　·　[版本记录](CHANGELOG.md)　·　[测试与边界](Docs/验证范围.md)　·　[第三方组件](ThirdParty/关于第三方组件.txt)

本仓库公开项目源码，暂未指定项目级开源许可证。第三方组件及示例中的商标、图标各有其权利归属。
