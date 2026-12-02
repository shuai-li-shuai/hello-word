# CAD 自动排料插件（AutoCAD 2023）

此仓库提供一个可在 AutoCAD 2023 中加载的 C#/.NET Framework 4.8 插件初版。它��图中选定的封闭 LWPOLYLINE 视为零件轮廓，并逐种询问排版数量；可自动增加板材，也可限定板材数量。排版结果写入 `NEST_BOARD` 和 `NEST_PARTS` 图层。

## 构建

需要 Windows、Visual Studio 2022（含 .NET Framework 4.8 targeting pack）及 AutoCAD 2023 ObjectARX/.NET 托管程序集。设置环境变量 `ACAD2023_DIR` 指向 AutoCAD 2023 安装目录（包含 `AcCoreMgd.dll`、`AcDbMgd.dll`、`AcMgd.dll`），然后执行：

```powershell
dotnet build .\src\CadNesting\CadNesting.csproj -c Release
```

如果安装位置非标准，可在 MSBuild 参数中指定：

```powershell
dotnet build .\src\CadNesting\CadNesting.csproj -c Release -p:ACAD2023_DIR="C:\Program Files\Autodesk\AutoCAD 2023"
```

## 加载与使用

1. 在 AutoCAD 2023 中执行 `NETLOAD`，加载 `src\CadNesting\bin\Release\net48\CadNesting.dll`。
2. 执行命令 `NESTPARTS`，选择封闭多段线轮廓。
3. 对选中的每条轮廓输入数量，依次输入板宽、板高、边距、零件间距。
4. 选择自动计算板数或手动指定板数，再设置旋转角度步进和位置搜索步长。
5. 结果按板材横向排列生成；未排入数量及面积利用率会显示在命令行。

## 当前版本的边界

- 这是可迭代的启发式排样初版，不保证全局最优；排样结果会受旋转步进和位置步长影响。更小步长通常更精细，但会明显增加搜索时间。
- 弧形多段线会在读取时按约 5 度的弧段采样，输出轮廓为折线近似；建议在正式加工前核对曲线精度。
- 目前支持简单封闭轮廓；带孔/岛、样条曲线、椭圆、块参照和复杂自交轮廓不在此版支持范围。
- 使用普通几何距离做间距检查，未考虑刀缝、切割顺序、共边切割、板材缺陷或锯切工艺约束。
- “自动计算”会逐件启发式增加板材；“手动指定”严格使用给定板数，无法放入的零件会计入未排数量。

请先在副本图纸上测试。输出轮廓为离散多段线，作为生产加工数据前应按设备要求复核。
