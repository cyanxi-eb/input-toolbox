using System;
using System.Collections.Generic;
using System.Linq;

namespace KeyboardTyper;

internal sealed class ActionDescriptor
{
    internal ActionKind Kind { get; }
    internal string Name { get; }
    internal string Category { get; }
    internal string Description { get; }

    internal ActionDescriptor(ActionKind kind, string name, string category, string description) =>
        (Kind, Name, Category, Description) = (kind, name, category, description);
}

internal static class ActionCatalog
{
    internal const int SchemaVersion = 2;
    internal static readonly IReadOnlyList<string> Categories = ["键盘", "鼠标", "流程", "应用与 AI"];
    internal static readonly IReadOnlyList<ActionDescriptor> Descriptors =
    [
        new(ActionKind.Text, "键盘文字", "键盘", "输入固定文字或变量"),
        new(ActionKind.Keys, "轻按键", "键盘", "按下再松开，可设置按住时长和重复"),
        new(ActionKind.KeyDown, "按下键", "键盘", "按住按键，直到松开动作或宏停止"),
        new(ActionKind.KeyUp, "松开键", "键盘", "释放同一条轨中按住的键"),
        new(ActionKind.Click, "鼠标点击", "鼠标", "点击屏幕或目标窗口坐标"),
        new(ActionKind.MouseDown, "按下鼠标", "鼠标", "移动到指定位置并按住按钮"),
        new(ActionKind.MouseUp, "抬起鼠标", "鼠标", "在指定位置释放按钮"),
        new(ActionKind.Move, "移动指针", "鼠标", "将鼠标移到目标位置"),
        new(ActionKind.Wheel, "滚动滚轮", "鼠标", "在指定位置向上或向下滚动"),
        new(ActionKind.Drag, "鼠标拖拽", "鼠标", "按住左键从起点拖至终点"),
        new(ActionKind.Wait, "等待", "流程", "按当前时钟等待"),
        new(ActionKind.LoopStart, "循环开始", "流程", "开始重复动作区段"),
        new(ActionKind.LoopEnd, "循环结束", "流程", "返回循环起点"),
        new(ActionKind.Parallel, "并行组", "流程", "同时运行多条轨，等待所有轨结束"),
        new(ActionKind.Launch, "打开应用", "应用与 AI", "启动本地 EXE"),
        new(ActionKind.Ai, "AI 文本", "应用与 AI", "调用本机模型生成变量"),
    ];

    internal static string NameOf(ActionKind kind) =>
        Descriptors.FirstOrDefault(item => item.Kind == kind)?.Name ?? kind.ToString();

    internal static ActionDescriptor Get(ActionKind kind) =>
        Descriptors.FirstOrDefault(item => item.Kind == kind) ??
        throw new ArgumentOutOfRangeException(nameof(kind));
}
