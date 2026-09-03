# PatChes 优化分析

Avalonia CDISC Define-XML 桌面应用。审查范围：`PatChes/`、`Validator.*`、`WhereClause/`、工程配置与仓库卫生。依据源码通读与交叉核对，未跑应用、未跑测试（仓库内无测试项目）。

## 总判断

功能已经能跑，当前最大的债不在“少几个页面”，而在数据正确性、导入内存、Define 导出可测性、工程可复现。

| 层 | 状态 |
|---|---|
| 产品功能 | SDTM 导入 / Define 编辑 / XML+Excel 导出 / Define 校验已接通 |
| 正确性 | 有几处会直接产出坏数据或空结果 |
| 性能 | XPT 全表进内存、Issue N+1、启动全表 UPDATE |
| 架构 | God VM + God 导出器 + 未接线的 P21 引擎 |
| 工程 | 本机 DLL、预发布包、无测试、无 CI |

不要先抽泛型仓库或重写 DataGrid。优先修正确性，再可构建，再导入性能。

---

## P0：先修，否则会丢数据 / 导出不合格

### 1. 删项目不级联

`ProjectService.DeleteProjectAsync` 只删 `Project` 一行。级联清理其实写在 `DatasetService.DeleteDatasetsByProjectIdAsync`（Issue / WhereClause / ValueLevel / Term / Variable / CodeList / Dataset / Method / Comment / Document / Dictionary），但删除项目路径没调用它，LiteDB 附件也不动。

```csharp
// PatChes/Services/ProjectService.cs
public async Task<int> DeleteProjectAsync(ProjectDto projectDto)
{
    return await sqlSugar.Deleteable(mapper.Map<Project>(projectDto)).ExecuteCommandAsync();
}
```

项目页看起来删了，Define 数据和 XPT/PDF 全成孤儿。

**改法**：删项目收口到 `IProjectService`，同一事务调现有级联删除，再按 `ProjectId` 清 LiteDB。

### 2. Value Level 的 Codelist 导不出去

`ValueLevel.CodeListUniqueId` 标了 `[SugarColumn(IsIgnore=true)]`，库里不落列。`CodeListId` 会存，但 `DefineXmlExportService.WriteItems` 直接用 `v.CodeListUniqueId`，查询还不 `Includes(CodeList)`。

```csharp
// PatChes/Models/ValueLevel.cs
[SugarColumn(IsIgnore=true)]
public string? CodeListUniqueId { get; set; }
```

```csharp
// PatChes/Services/DefineXmlExportService.cs  WriteItems
foreach (var v in levels.Where(x => HasConditions(x, whereByValueLevel)))
{
    Item(..., v.CodeListUniqueId, ...);
}
```

UI 上看 Codelist 还在，Define-XML 的 ValueList ItemDef 没有 `CodeListRef`。`Term.CommentUniqueId` 同样是 `IsIgnore`，一并核对。

**改法**：导出按 `CodeListId` 查 `UniqueId`，或去掉 `IsIgnore` 持久化。

### 3. 标准数据已迁 setting 库，旧查询还在查 `ProjectId == 0`

模板在 `cdisc_setting.db` 的 `DatasetTemplate` / `VariableTemplate`。新 API（`GetAvailableSettingDatasetsAsync`、`GetAvailableSettingVariableTemplatesAsync`）是对的。旧路径还活着：

- `VariableService.GetAvailableVariablesAsync`：添加变量对话框在用（`VariableViewModel`）
- `DatasetValidator`：Dataset Label/Class 校验打 `ProjectId == 0`

结果：加标准变量列表空、Dataset 标准校验永远对不上。

**改法**：这几处全部改 `QueryableWithAttr<VariableTemplate/DatasetTemplate>`，删掉 `ProjectId == 0`。

### 4. XPT 导入把整表物化成字符串

`FileViewModel.ParseStandardSdtmFile` 和 `ValueLevelsViewModel.ReadXptVariables` 同一套：LiteDB → `MemoryStream` → 全部 `DataRecord` → 每列再 `Select(GetValue).ToList()`。AE/LB 几十万行会到 GB 级托管堆。

**改法**：抽 `ISdtmXptImportService`，流式只收 metadata、distinct codes、ValueLevel 键；两处共用；加进度和取消。

### 5. 本机 HintPath，别人编不过

```xml
<!-- PatChes/PatChes.csproj -->
<HintPath>..\..\..\Desktop\prodatagrid_dll\avalonia12\Avalonia.Controls.DataGrid.dll</HintPath>
```

干净 clone / CI 直接 MSB3245。同时还叠了 AtomUI DataGrid + 自研 `PatChes.Controls.DataGrid`（3000+ 行），三套表格。

---

## P1：高价值

### 数据 / 启动

- **无 schema 版本**：每次启动 `InitTables` + `FixHasErrorsDefault` 对十余张表全表 `UPDATE ... COALESCE`，还有手写 `ALTER TABLE`。SQLite 改列类型会 silently 错位。应改成 `SchemaVersion` + 有序迁移，启动不要堵 UI 线程。
- **单例 `SqlSugarClient` 不是 `SqlSugarScope`**：多 VM 并发写 + `BeginTran`，SQLite 容易 `database is locked`。
- **Issue N+1**：打开 CodeList/Term 页，每行 `RestoreIssuesAsync` / `SyncErrorDictionaryAsync` 各打一次库。应一次按项目+类型拉回，批量 DELETE+INSERT；给 `(ProjectId, EntityType, EntityId)` 加索引。
- **删 Dataset 不干净**：`DeleteDatasetAsync` 的 `DeleteNav` 只带 Variables，不删 ValueLevel/WhereClause。
- **`Variable.IsPremVariable`**：`Core` 为 null 时 `Core.Equals(...)` NRE。

### UI / VM

- **`FileViewModel` ~1376 行 God VM**：XPT 解析、CodeList 合并、aCRF PDF、直接 `Insertable`。业务应下沉。
- **9+ 个 Define VM 复制粘贴**：Save/Discard/DeleteSelected/`HasChanges`/搜索筛选几乎逐行相同；`ConfirmNavigationRequest` 全部 `continuationCallback(true)`，未保存切页会丢编辑（`UnsavedChangesDialog` 已有，没接到导航上）。
- **ValueLevel `SourceCache` 用 `Id` 做 key**：`AddValueLevelAsync` 新建行 Id=0，连续点 Add 会覆盖成一行。
- **WhereClause 编辑会抛到 UI**：`UpdateWhereClausesAsync` 调 `WhereClauseParser.Parse`，无 try/catch；Options 声明了 `AllowOr` 但实现永远只要 AND。
- **LookupStore / DynamicData 订阅不释放**：导航反复进出会叠 pipeline。
- **`Origins.AddRange` 不 Clear**：反复进 SDTM Define，Origin 下拉重复。

### 导出 / 校验

- **`DefineXmlExportService` 547 行过程式 XML**：绑 `CurrentProject`，OID/WhereClause 自写正则，和 `WhereClauseParser` 是两套解析器。`GenerateXmlAsync` 整串 round-trip（MemoryStream → string → Normalize → bytes）。仓库零测试。
- **`TranslatedText` 不写 `xml:lang`**：命名空间声明了没用。
- **`DefineValidator` 1679 行 God class**：每次校验重编译 XSD + 整树 DOM；`DefineIssueContextResolver` 再 parse 一次。规则 ID 硬编码约 134 个，Schema 失败靠英文 XSD 句子猜规则。
- **`Validator.Core` 未接线**：主应用零处 `using P21.Validator.Core`，却每次构建 ~70 个文件。活路径是 `Validator.Define` + `SasTransportDataSource`。

### 工程

| 问题 | 证据 |
|---|---|
| 预发布包进生产 | LiteDB 6 prerelease、SqlSugar preview、MiniExcel preview、PdfPig alpha、Mapster pre |
| TFM 分裂 | 主应用 `net10.0`，Validator.* `net9.0`，无 `global.json` |
| 无测试 / 无 CI | sln 六个项目全是产品代码 |
| gitignore 不管 `*.db` | `PatChes.db` / `cdisc_setting.db` 随时会被 `git add .` |
| 已跟踪垃圾 | `tmp_define_*.json`、`Scripts/insert_code_list_term.sql`（7.8 MB）、空的 `SeedDictionaryVersion.sql` |
| 双 Excel / 双 MVVM | ClosedXML + MiniExcel；CommunityToolkit + ReactiveUI |

---

## P2：值得做，但别插队

- 已统一 `WithoutError` 接口命名，并删除 Dataset 的重复入口。
- Documents/Dictionaries/Issue 仍 `Clear+AddRange`，Define 页已用 DynamicData。
- `CommentsView` 每次激活 `Delay(250)` 重载。
- `VariablesView.axaml` 近 500 行注释掉的旧 DataGrid。
- `App.axaml.cs` 把迁移、种子、DI 揉在一起，应抽 `DatabaseBootstrapper`。
- WhereClause 的 Evaluator / ARM 未接线；`RootNamespace` 还是 `Net.Pinnacle21.Define`。
- 无 LICENSE；CDISC 术语 SQL 在仓库里，对外分发有合规风险。

---

## 建议落地顺序

1. **正确性（1–2 天）**  
   删项目级联 · ValueLevel Codelist 导出 · `ProjectId==0` 改模板库 · `IsPremVariable` 空安全 · ValueLevel Id=0 key · 导航未保存拦截

2. **可构建（半天）**  
   ProDataGrid 进 `libs/` 或 NuGet · gitignore 加 `*.db` · 从索引拿掉 `tmp_define_*.json`

3. **导入性能（2–3 天）**  
   XPT 流式解析抽服务，合并 File / ValueLevels 两处读取

4. **导出可测（2–3 天）**  
   导出输入改显式模型；WhereClause 只用一套 parser；夹具黄金 XML；Schema 缓存

5. **工程底座**  
   Validator.* 升 `net10.0`、去掉 `Validator.Core` 引用、钉稳定包、加 `Validator.Define` + `WhereClauseParser` 测试项目

---

## 附录：模块活死对照

| 模块 | TFM | 主应用是否真正使用 | 结论 |
|---|---|---|---|
| **Validator.Define** | net9.0 | 是。`IDefineValidator` 已注册 | 活的生产路径 |
| **WhereClause** | net10.0 | 部分。只有 `WhereClauseParser` 被 ValueLevels 使用 | 半活：解析器在用；Evaluator / ARM 未接线 |
| **Validator.Data** | net9.0 | 部分。`SasTransportDataSource` 用来读 XPT | 半活：XPT 读取是刚需 |
| **Validator.Api** | net9.0 | 部分。主应用只用 `SourceOptions` / `ValidationOptions` | 半活：引擎契约未接线 |
| **Validator.Core** | net9.0 | 否。主应用零处 `using P21.Validator.Core` | 未接线遗产 |

---

## 附录：审查范围

- `PatChes/App.axaml.cs`、`PatChes.csproj`、`.gitignore`、`README.md`
- `PatChes/Services/**`、`PatChes/Models/**`、`PatChes/ViewModels/**`
- `DefineXmlExportService`、`DefineExcelExportService`
- `Validator.Api` / `Validator.Core` / `Validator.Data` / `Validator.Define`
- `WhereClause`

未执行：`dotnet restore` / `dotnet build` / 桌面 UI 操作验证。
