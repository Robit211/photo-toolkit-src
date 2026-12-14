# 照片工具 · Photo Toolkit

Windows 本地照片库工具：把相机照片按 **相机 / 年 / 月** 自动归档，并提供浏览、筛选、评分、删除的管理器。

- **管理器**：C# + WPF（.NET 8），虚拟化网格，万张照片不卡
- **导入工具**：PowerShell 版（`legacy/powershell/`），暂保留可用
- 数据完全本地，无数据库、无网络请求；索引与标记都是可读的 JSON


<p align="center"><img src="docs/images/icon.png" width="128" alt="应用图标"></p>

![导入窗口](docs/images/import-window.png)


---

## 功能

### 照片管理器（C# / WPF）

| 能力 | 说明 |
|---|---|
| 虚拟化网格 | 只渲染可见行，6,000+ 组照片连续滚动不卡顿 |
| 自适应列数 | 窗口变宽自动多排，无需分页 |
| 右侧预览 | 大图 + 名称、相机、机身型号、拍摄时间、星级、标记、大小、路径 |
| 评分与标记 | 1–5 星、保留 / 淘汰，键盘流操作，实时写回 `marks.json` |
| 多选 | Ctrl 点选、Shift 连选、Ctrl+A 全选 |
| RAW+JPG 合并 | 同一次拍摄的 `.JPG` + `.NEF` 合成一个条目，打分同时作用于两者 |
| 竖拍自动旋转 | 按 EXIF Orientation 旋转缩略图与预览 |
| 视频封面 | 用系统 Shell 缩略图接口取视频首帧作封面，无需 ffmpeg；视频瓦片带「视频」角标 |
| 双击打开 | 用系统默认程序打开（RAW+JPG 组默认开 JPG） |
| 打开所在文件夹 | 按钮或 `Ctrl+O`，在资源管理器里选中该照片 |
| 右键菜单 | 打开原图 / 所在文件夹 / 打分 / 标记 / 删除 |
| 预览缩放 | 「适应」与「100%」切换，100% 时可滚动查看细节 |
| 撤销标记 | `Ctrl+Z` 撤销最近一次打分/标记（最多 50 步） |
| 状态记忆 | 窗口大小位置、筛选与排序选择、缩略图档位都会记住 |
| 视频播放 | 预览区可内嵌播放（▶ 播放 / 空格），支持系统解码器能解的格式 |
| 导出 | 按筛选或选中导出到文件夹，可选连 RAW、生成 HTML 联系表（含缩略图，可直接分享） |
| 库体检 | 检查缺失文件、缺缩略图、孤立缩略图、无机身型号、年月不符、重复内容（可选深度哈希） |
| 标签 | 自由多标签（`#婚礼` `#夜景`），瓦片显示前两个；可按标签筛选；批量增删 |
| 标签存储 | `_缓存\tags.json`，键用「文件名\\|字节数」指纹，照片换目录不丢 |
| 多选拖拽 | 选中多张后拖动任意一张，会拖出全部选中项 |
| 拖拽复制 | 拖到资源管理器即复制；Shift 拖出整组（JPG+NEF） |
| 删除到回收站 | 可还原；同时从索引中移除，保持数据一致 |
| 排序 | 拍摄时间 新→旧（默认）/ 旧→新、文件名、相机、文件大小 |
| 筛选 | 相机 / 年 / 月 / **类型(全部/仅照片/仅视频)** / 文件名关键字 / 标记状态 |
| 导入照片 | 界面内选来源目录，自动按「相机\年\年-月」归档；预演 → 执行；判重、并发、视频单独归位 |
| 相机规则可配置 | 照片库根目录 `cameras.json` 里增删规则，支持任意正则与编号区间，无需重新编译 |
| 新相机自动归类 | 未匹配规则的照片按 EXIF 机型自动建目录（如 `05-Z-6_2`），零配置也不丢 |
| 更新索引 | 界面内一键增量扫描（新增/修改/删除），自动补生成缩略图 |
| 启动自检 | 打开即后台增量检查索引，发现变化自动刷新，无需手动点 |
| 备份校验 | 生成 SHA-256 清单（增量），可校验缺失/损坏；一键导出索引与标记 |

### 导入工具（PowerShell，旧版）

按 相机 → 年 → 年月 归档；EXIF 识别相机与拍摄时间；判重；并发复制；预演模式；后台线程。
详见 `legacy/powershell/导入工具说明.md`。

---

## 快速开始

### 环境

- Windows 10 / 11（64 位）
- 管理器：**.NET 8 Desktop Runtime**（或直接用「独立版」免安装）
- 导入工具：Windows PowerShell 5.1（系统自带）

### 构建

```powershell
# 构建管理器（框架依赖，体积小）
powershell -ExecutionPolicy Bypass -File .\build.ps1

# 另出独立单文件版（不依赖目标机器装 .NET）
powershell -ExecutionPolicy Bypass -File .\build.ps1 -SelfContained
```

产物：

```
dist\
├─ 照片管理器\
│  ├─ PhotoManager.exe
│  ├─ config.ini
│  └─ (运行库文件)
└─ 照片管理器-独立版\        (加 -SelfContained 时)
```

### 运行

```powershell
.\dist\照片管理器\PhotoManager.exe --root "D:\照片库"
```

不传 `--root` 时使用「图片」目录下的 `照片库`。

### 诊断参数

| 参数 | 作用 |
|---|---|
| `--selftest` | 只载入索引，输出统计后退出（`selftest.txt`） |
| `--marktest` | 验证评分标记读写往返 |
| `--layoutcheck` | 开窗后输出布局尺寸（`layout.txt`） |
| `--shot <路径>` | 把主窗口渲染成 PNG 后退出 |
| `--shotimport <路径>` | 把导入窗口渲染成 PNG 后退出 |
| `--indexbuild [--full]` | 命令行构建/增量更新索引 |
| `--importtest <来源> --root <库>` | 命令行跑一遍导入（用于验证） |
| `--manifest <备份目录>` | 命令行生成/更新 SHA-256 清单 |
| `--verify <备份目录>` | 命令行校验清单 |
| `--fptest` | 检查评分指纹匹配情况 |
| `--sorttest` | 检查默认排序（拍摄时间倒序）是否正确 |
| `--healthtest [--deep]` | 命令行跑库体检，`--deep` 逐文件哈希确认重复 |
| `--exporttest <目录>` | 命令行导出前 12 张，验证导出与联系表 |
| `--noautocheck` | 启动时不做索引自检 |

---

## 测试

```powershell
powershell -ExecutionPolicy Bypass -File .\run-tests.ps1
powershell -ExecutionPolicy Bypass -File .\run-tests.ps1 -Rebuild -TempDir F:\_testtmp
```

19 个用例（xUnit v3，运行约 0.5 秒），覆盖：

| 模块 | 覆盖点 |
|---|---|
| `ThumbMaker` | 缩略图命名稳定性、`IsValid` 拒绝缺失/过小/损坏文件、原子写 |
| `FileMover` | 移动、同名改名、同目录跳过、源文件缺失、撤销、撤销冲突 |
| `AtomicFile` | 覆盖留 `.bak`、主文件丢失后可恢复 |
| `MarksStore` | 指纹 = 文件名+大小，路径变化不影响标记 |
| `TagStore` | 标签落盘往返 |
| `CameraRules` | 品牌剥离、非法字符、下划线归一、配置自动生成 |
| `TileMetrics` | 三档尺寸与图片区高度 |
| `Importer` | 源在目标内判定 |

> 测试工程用 xUnit v3 的独立运行器（不依赖 `vstest` 测试宿主），因此受限环境也能直接跑。

## 持续集成

`.github/workflows/ci.yml`：推送到 GitHub 后在 `windows-latest` 上还原 → 构建 Core / 管理器 / 测试 → 跑单元测试。

## 安装包

```powershell
powershell -ExecutionPolicy Bypass -File .\installer\build-installer.ps1
powershell -ExecutionPolicy Bypass -File .\installer\build-installer.ps1 -SelfContained   # 单文件、免装 .NET
```

产物：

| 文件 | 说明 |
|---|---|
| `dist\照片管理器-发布\` | 发布出来的程序文件 |
| `dist\照片管理器-安装包.msi` | MSI 安装包（约 3 MB；自包含版约 80 MB） |

安装包特性：

- **按用户安装**到 `%LOCALAPPDATA%\照片管理器`，不需要管理员权限
- 自动创建桌面 + 开始菜单快捷方式，带图标
- 从「应用和功能」可正常卸载，卸载时清理快捷方式
- 升级时自动替换旧版本（MajorUpgrade）

> 构建 MSI 需要 WiX v5：`dotnet tool install --global wix --version 5.*`
> （WiX v7 需要接受 OSMF 付费维护条款，本项目用免费的 v5）
## 键盘快捷键

| 按键 | 作用 |
|---|---|
| `1`–`5` | 打星 |
| `0` / `U` | 清除星级与标记 |
| `X` | 标记「淘汰」 |
| `P` | 标记「保留」 |
| `←` / `→` | 上一张 / 下一张 |
| `Delete` | 删除到回收站（需确认） |
| `Ctrl+A` | 全选当前筛选结果 |
| `Ctrl+O` | 在资源管理器里打开所在文件夹 |
| `PageUp` / `PageDown` | 上/下翻三屏 |
| `Home` / `End` | 跳到第一张 / 最后一张 |
| `Ctrl+Z` | 撤销上一步打分或标记 |
| `T` | 给选中照片打标签 |
| `Esc` | 取消选择 |
| 双击 | 打开原图 |
| 拖动 | 拖到资源管理器 = 复制；Shift 带 RAW |

选片流程：`筛选「未评分」→ 逐张打星，废片按 X → 筛选「淘汰」→ Delete → 筛选「≥4 星」得到精选`。

---

## 数据格式

照片库目录：

```
照片库\
├─ 01-D7200\2025\2025-06\DSC_0524.JPG
├─ 02-Z62\2026\2026-01\DSC_0001.NEF
└─ _缓存\
   ├─ index.json     索引（每文件一条：路径、大小、相机、时间、方向、缩略图）
   ├─ marks.json     评分与标记
   └─ thumbs\        缩略图缓存
```

`cameras.json`（照片库根目录，首次运行自动生成）：\n\n```json\n{\n  "rules": [\n    { "folder": "01-D7200", "model": "d7200", "pathTag": "d7200", "minNum": 3000, "maxNum": 9999 },\n    { "folder": "02-Z62", "model": "z\\\\s*6_2|z6_2", "pathTag": "nz6|z62|z6_2", "minNum": 1, "maxNum": 2999 }\n  ]\n}\n```\n\n另有两项保护：\n\n- `skipFolders`：导入时整目录跳过的名字（默认 `03-选片`、`04-商用出片`、`09-未识别相机`），避免把手工分类目录重新打散\n- `suspiciousDateDays`（默认 180）：同批照片里 EXIF 日期离群时，预演表里标「⚠ 拍摄时间可疑」，用于发现相机时钟被重置\n\n另有 `unknownCameraFolder`：\n\n- `"auto"`（默认）：未匹配任何规则时，用 EXIF 机身型号自动建目录，如 `05-Z-6_2`\n- 固定名字（如 `"09-未识别相机"`）：全部塞进这一个目录\n\n改完保存即生效；解析失败会回落到内置规则并在导入进度里提示。\n\n`tags.json`（标签，键用指纹，移动不丢）：\n\n```json\n{"dsc_0537.jpg|15649129":["婚礼","精选"]}\n```\n\n`marks.json`：

```json
{"01-D7200\\2025\\2025-06\\DSC_0524.JPG":{"r":4,"f":"keep"}}
```

- `r` 星级 0–5，`f` 为 `keep` / `reject` / 空
- 键有两种，**双写**：`文件名|字节数` 指纹（照片换目录、改名都还能对上）+ 旧版相对路径（兼容 PowerShell 版）
- 读取时优先指纹，其次旧路径；首次保存会自动备份旧文件为 `marks.json.bak`

---

## 项目结构

```
photo-toolkit\
├─ build.ps1
├─ src\
│  ├─ PhotoToolkit.Core\        类库：索引、标记、缩略图缓存、回收站
│  │  ├─ Models.cs              IndexItem / PhotoGroup / RowVm
│  │  ├─ Library.cs             载入索引并归组、切行、从索引移除
│  │  ├─ MarksStore.cs          评分标记读写（原子写）
│  │  ├─ ThumbCache.cs          WIC 解码 + 方向旋转 + LRU 缓存
│  │  ├─ RecycleBin.cs          SHFileOperation 删除到回收站
│  │  ├─ Exif.cs                机型/拍摄时间/方向/内嵌缩略图解析
│  │  ├─ ThumbMaker.cs          缩略图生成（md5 命名，与旧版一致）
│  │  ├─ IndexBuilder.cs        索引全量/增量构建
│  │  ├─ Importer.cs            相机识别、日期、判重、并发复制/移动
│  │  ├─ FileLauncher.cs        用默认程序打开文件
│  │  └─ Backup.cs              SHA-256 清单生成与校验
│  ├─ PhotoManager.Wpf\         WPF 界面（MainWindow + ImportWindow + BackupWindow）
│  └─ launcher\                 旧版启动器源码（PowerShell 版配套）
├─ legacy\powershell\           旧版 PowerShell 实现与文档
└─ docs\images\
```

---

## 性能（实测，11,354 个文件 / 6,087 组）

| 指标 | 数值 |
|---|---:|
| 索引载入 + 归组（含标记套用） | **217–249 ms** |
| 工作集内存（首屏） | 150–182 MB |
| 缩略图缓存上限 | 1,500 张（LRU 自动淘汰） |
| exe 体积（框架依赖） | 149 KB |

旧版 PowerShell 实现的同类操作约为 2.5–3 秒，新版本快约 10 倍。

---

## 已知限制

- 全部功能已内置：导入、索引、浏览、评分、删除都不再依赖 PowerShell\n- 出错不会静默消失：未处理异常写日志并弹窗，日志在 `%LOCALAPPDATA%\\PhotoToolkit\\error.log`（不可写时回退到 `<照片库>\\_缓存\\error.log`）
- 只支持单个照片库根目录
- 视频缩略图依赖系统已装解码器；无解码器的格式（如部分 HEVC）只显示占位
- NEF 不解析像素，直接靠同名 JPG 的缩略图；无同名 JPG 时显示占位
- 搜索只匹配文件名
- 无标签（Tag）、人脸识别、相似图去重

## Roadmap

- [x] 索引构建与增量更新移植到 C#
- [x] 导入工具迁移到 WPF，共用 Core
- [x] 备份校验（SHA-256 清单）
- [x] 评分键改为指纹，移动后不失联
- [ ] 按星级导出 / HTML 联系表
- [ ] 自包含单文件发布脚本（已支持 `-SelfContained`，待验证体积）

---

## 许可证

[MIT](LICENSE)
