# PaChes

PaChes 是一款面向临床数据工作的桌面小工具，用来整理 SDTM / ADaM 数据定义、导入 XPT 数据、编辑 Define 元数据、生成 Define-XML / Excel，并在导出前检查错误。

不需要写代码，打开即用。下面用一组界面截图带你快速了解它。

> 说明：本文截图均使用演示数据（DEMO 项目），不代表任何真实研究。

## 界面一览

### 1. 项目管理

在「项目管理」里维护多个研究项目：新建、修改、删除项目，并在顶部随时切换当前项目。

![项目管理](docs/screenshots/01-projects.png)

### 2. SDTM Define 管理 — Datasets（数据集）

选中项目后进入「SDTM Define 管理」，顶部一排标签页覆盖 Define 的各个组成部分：Datasets、Variables、Value Levels、Code Lists、Terms、Methods、Comments、Dictionaries、Documents、Define Issues。

- 表格支持搜索、筛选、排序、批量勾选和批量删除、直接编辑单元格。
- 有问题的行会高亮标红，方便定位。
- 右上角「从模板导入」可基于标准模板快速生成数据集定义。

![数据集](docs/screenshots/02-datasets.png)

### 3. Variables（变量）

每个数据集下的变量清单，包括变量名、标签、数据类型、长度、格式等，同样支持编辑与校验提示。

![变量](docs/screenshots/03-variables.png)

### 4. Value Levels（值级别）与悬浮工具条

鼠标移到单元格上会出现悬浮工具条，可快速「在编辑器中打开」或「删除」当前条目（删除按钮为红色，避免误触）。对 WhereClause 这类需要条件表达式的字段，还可以点开编辑器按行搭建条件。

![值级别与悬浮工具条](docs/screenshots/04-value-levels-floating-bar.png)

有问题的单元格会标红并带红色错误图标。把鼠标停在错误单元格上，会弹出提示框说明具体问题（例如下图提示这条 WhereClause 与前面的记录重复）：

![单元格错误提示](docs/screenshots/11-cell-error-message.png)

### 5. WhereClause 编辑器

所见即所得地编辑条件表达式：上方实时显示表达式预览，下方逐行选择变量、比较符和取值，支持添加条件行。

![WhereClause 编辑器](docs/screenshots/05-whereclause-editor.png)

### 6. 生成与验证（Define Issues）

- 「预览」可以按最终文档的样式直接打开 Define-XML，方便导出前核对内容（下图为示例项目）。
- 「生成」用于导出 Define-XML（支持 Define-XML 2.1）或 Excel。
- 在「Define Issues」页面点击「验证 Define XML」，工具会检查 XML 结构、引用完整性和内容规则，并把问题逐条列出（含 Pinnacle 21 ID 与说明）。修复后重新验证即可。

![Define-XML 预览](docs/screenshots/10-define-preview.png)

![验证结果](docs/screenshots/06-define-issues.png)

### 7. 偏好设置：主题、语言、动画

点击右上角「偏好设置」可以随时调整：

- 界面主题：跟随系统 / 浅色 / 深色；
- 界面语言：简体中文 / English；
- 动画效果：完整 / 精简 / 关闭。

![偏好设置](docs/screenshots/07-preferences.png)

切换为英文界面：

![英文界面](docs/screenshots/08-english.png)

切换为深色主题（悬浮工具条会自动反色为白底，保持清晰可见）：

![暗色主题](docs/screenshots/09-dark-theme.png)

## 主要功能

- **项目管理**：多项目切换、SDTM / ADaM 数据类型选择。
- **Define 元数据维护**：Datasets、Variables、Value Levels、Code Lists、Terms、Methods、Comments、Dictionaries、Documents 等，支持搜索、筛选、批量删除、行内编辑和校验提示。
- **条件表达式（WhereClause）**：可视化编辑器，实时预览表达式。
- **SDTM XPT 导入**：读取 SAS Transport 文件，自动生成数据集和变量元数据，推导数据类型、长度与小数位，并生成 SUPPQUAL、TS、TSVAL 等值级别。
- **标准与受控术语**：关联标准元数据与受控术语，自动维护引用关系。
- **安全删除**：删除被引用的对象（如 Code List、Method、Comment）前会先列出引用位置，可选择「只删除对象」或「删除并清空引用」。
- **预览与导出**：按文档样式预览 Define-XML，导出 Define-XML 2.1、Excel。
- **自定义验证**：在 Define Issues 页面一键验证，问题逐条定位。
- **个性化界面**：中英文切换、浅色 / 深色主题、动画效果可调。

## 快速上手

1. 在「项目管理」里新建或选择一个项目。
2. 在「项目配置」里选择 SDTM 或 ADaM 数据类型。
3. 在「文件」页面上传项目文件（如 SDTM XPT、PDF 等）。
4. 对 XPT 文件执行标准数据加载，自动生成数据集与变量定义。
5. 在 Datasets、Variables、Value Levels 等页面检查并调整元数据。
6. 补充 Code Lists、Terms、Comments、Methods、Documents、Dictionaries。
7. 点击「预览」检查内容，点击「生成」导出 Define-XML 或 Excel。
8. 在「Define Issues」页面点击「验证 Define XML」，根据结果修复问题后重新验证。

## 运行与数据存放

- 系统要求：Windows。
- 解压发布包后直接运行 `PatChes.exe` 即可，无需安装其他组件。
- 项目数据保存在本机 `文档\PatChes`（`Documents\PatChes`）目录下，包括项目数据库和上传的文件；也可以设置环境变量 `PATCHES_DATA_DIRECTORY` 指向自定义目录。
- 应用内含 SDTM 标准元数据和受控术语，可离线使用。
- 本地数据默认不上传，请按所在机构的数据管理要求妥善保管。

## 已知限制

- 项目仍在持续开发中，部分验证规则和工作流还在完善。
- 当前验证规则已覆盖 XML 结构、OID/ID 重复、引用完整性、CodeList、Method、Comment、ValueList、Document、Origin 等核心检查，其余规则会陆续补充。
- 暂未提供正式安装包、自动更新机制。
- 数据库为本地文件，不支持多人同时编辑同一份数据。

## 许可

当前仓库未声明正式开源许可证。未经项目维护者确认，不应将本项目或其中的规则数据作为公开发行组件使用。
