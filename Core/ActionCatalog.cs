using System;
using System.Collections.Generic;
using System.Linq;

namespace KeyboardTyper;

internal sealed class ActionDescriptor
{
    internal ActionKind Kind { get; }
    internal string Name { get; }
    internal string Description { get; }

    internal ActionDescriptor(ActionKind kind, string name, string description) =>
        (Kind, Name, Description) = (kind, name, description);
}

internal static class ActionCatalog
{
    internal const int SchemaVersion = 1;
    internal static readonly IReadOnlyList<ActionDescriptor> Descriptors =
    [
        new(ActionKind.Text, "键盘文字", "输入固定文字或变量"),
        new(ActionKind.Keys, "按键组合", "发送导航键和组合键"),
        new(ActionKind.Click, "鼠标点击", "点击屏幕或目标窗口坐标"),
        new(ActionKind.Wait, "等待", "按当前时钟等待"),
        new(ActionKind.Launch, "打开应用", "启动本地 EXE"),
        new(ActionKind.LoopStart, "循环开始", "开始重复动作区段"),
        new(ActionKind.LoopEnd, "循环结束", "返回循环起点"),
        new(ActionKind.Ai, "AI 文本", "调用本机模型生成变量"),
    ];

    internal static string NameOf(ActionKind kind) =>
        Descriptors.FirstOrDefault(item => item.Kind == kind)?.Name ?? kind.ToString();

    internal static ActionDescriptor Get(ActionKind kind) =>
        Descriptors.FirstOrDefault(item => item.Kind == kind) ??
        throw new ArgumentOutOfRangeException(nameof(kind));
}
