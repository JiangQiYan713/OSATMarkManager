# OSAT Mark 不良品跳过管理

前工程录入每条 LF 的不良单元，Mark 工程扫码后自动换算成 laser 跳过命令。运行于 Windows 10 x64，单个 exe，无需安装运行库。

![不良录入](docs/map.png)
![打标执行](docs/mark.png)
![编号规则](docs/numbering.png)
![其它工程方向](docs/recipe.png)
![单元格代码](docs/codes.png)

## 使用步骤

1. 把 `OsatMarkManager-v版本号.exe` 放在有写入权限的文件夹（不要放 `Program Files`），启动后会生成 `config.yml`。
2. 前工程 ENG 在“数据设置”中把所有电脑指向同一个 NAS 目录。
3. Admin 在“品种配方”中新建品种：基本与布局 → Mark 摆放 → 编号规则 → 其它工程方向 → 单元格代码，然后发布。
4. 前工程 OP 新建或扫码打开批次，点选或框选不良，保存并确认完成；可打印 LF 条码。
5. Mark OP 扫 LF 条码，核对预览后发送；打标结束后点击“打标完成，全部恢复为 1”。

更新程序：关闭后把新版 exe 放到同一文件夹，删除旧版 exe。配置和数据会保留。

## 核心规则

- 不良只按一个**标准编号**保存（按 Mark 入料俯视图编号）。各工程画面和 laser 顺序都由它换算。
- 缺口边、多孔边和树脂面互相制约：旋转 180° 树脂面不变，翻面时只有一条边反向。填写矛盾时禁止发布。
- 单元格代码可设颜色和形状（色块、三角、打叉、打圈、方框），只影响画面，不影响打标。
- V0.3 起编号按 Mark 视图定义。旧配方读取时自动换算，单元编号不变；旧版程序不能读取新配方，所有电脑须一起升级。
- 配方发布后不可修改，只能发布新版本；已有批次继续使用原版本。
- 多人同时修改同一批：不同单元自动合并，同一单元不一致时列出冲突，由操作者选择。
- OP 只能取消本工程标记的不良，ENG 可修改全部。
- 命令始终从 `CEL=00001` 开始，数字个数等于单元总数。发送前核对程序号、长度和 0 的个数。
- 重复执行必须选择原因；第 3 次起需要 Mark ENG。
- 没有收到应答时记为“结果未知”，不算成功，也不自动重发。
- 跳过设置未恢复前禁止发送下一条。该状态保存在本机 `state/`，重启或 NAS 断线后仍可恢复。

## 目录

| 位置 | 内容 |
|---|---|
| `config.yml` | 本机设置：数据目录、laser 地址、扫码枪 |
| `data/` 或 NAS | `lots/` 批次和履历、`recipes/` 配方、`index/` 查找索引、`locks/` 保存锁 |
| `logs/` | laser 收发记录、异常记录 |
| `state/` | 尚未恢复的 laser 状态 |

LF 条码为 Code 128：`SPL No` + `+` + `品种名`，分隔符可在 `config.yml` 修改。

## 开发

需要 .NET 10 SDK。

```bash
dotnet test          # 全部测试，界面测试会连接内置 laser 模拟器
./publish.sh         # 生成 publish/ 下的 Windows 单文件程序
```

离线试用：运行 `LaserSim-v版本号.exe 50001 401 297`（端口、程序号、单元数），再把 laser 地址设为 `127.0.0.1`。

| 项目 | 说明 |
|---|---|
| `src/OsatMark.Core` | 映射、存储、合并、laser 协议、打标流程 |
| `src/OsatMark.App` | Avalonia 界面 |
| `src/OsatMark.LaserSim` | laser 模拟器 |

预留接口：`IAuthService`（登录）、`ILotResolver`（由 SPL No 查批次）、`ILotRepository`（MariaDB）、`CompletionWatcher`（laser 完工信号）。
