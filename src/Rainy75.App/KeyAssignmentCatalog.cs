namespace Rainy75.App;

internal sealed record KeyAction(string Label, uint Code);

internal sealed record KeyCategory(string Label, IReadOnlyList<KeyAction> Actions);

internal static class KeyAssignmentCatalog
{
    internal static IReadOnlyList<KeyCategory> Categories { get; } =
    [
        new("标准键盘按键", KeyboardActions()),
        new("鼠标基本按键", [
            new("左键", 0x100100), new("中键", 0x100400), new("右键", 0x100200),
            new("前进", 0x101000), new("后退", 0x100800)]),
        new("火力键", []),
        new("多媒体按键", [
            Consumer("媒体播放器", 0x183), Consumer("播放 / 暂停", 0xCD), Consumer("停止", 0xB7),
            Consumer("上一曲", 0xB6), Consumer("下一曲", 0xB5), Consumer("降低音量", 0xEA),
            Consumer("提高音量", 0xE9), Consumer("静音", 0xE2), Consumer("浏览器主页", 0x223),
            Consumer("网页刷新", 0x227), Consumer("网页停止", 0x226), Consumer("网页返回", 0x224),
            Consumer("网页前进", 0x225), Consumer("收藏夹", 0x22A), Consumer("网页搜索", 0x221),
            Consumer("我的电脑", 0x194), Consumer("计算器", 0x192), Consumer("邮件", 0x18A)]),
        new("系统功能", [new("电源", 0x400100), new("睡眠", 0x400200), new("唤醒", 0x400300)]),
        new("办公按键", [
            Shortcut("打开", 'O'), Shortcut("新建", 'N'), Shortcut("撤销", 'Z'), Shortcut("保存", 'S'),
            Shortcut("复制", 'C'), Shortcut("剪切", 'X'), Shortcut("粘贴", 'V'), Shortcut("查找", 'F'),
            Shortcut("全选", 'A'), new("缩小", 0x20102D), new("放大", 0x20102E)])
    ];

    public static uint Fire(byte interval, byte repeats) => 0x140000u | (uint)(interval << 8) | repeats;

    internal static IReadOnlyList<KeyAction> Standard => Categories[0].Actions;

    private static KeyAction Consumer(string label, int usage) =>
        new(label, 0x300000u | (uint)(((usage & 0xff) << 8) | (usage >> 8)));

    private static KeyAction Shortcut(string label, char key) =>
        new(label, 0x201000u | (uint)(key - 'A' + 4));

    private static List<KeyAction> KeyboardActions()
    {
        var keys = new List<KeyAction> { new("禁用", 0x200000) };
        for (var i = 0; i < 26; i++)
        {
            keys.Add(new(((char)('A' + i)).ToString(), 0x200004u + (uint)i));
        }
        for (var i = 0; i < 10; i++)
        {
            keys.Add(new(((i + 1) % 10).ToString(), 0x20001eu + (uint)i));
        }
        Add(0x28, ["Enter", "Esc", "Backspace", "Tab", "Space", "-", "=", "[", "]",
            "\\", "非美式 #", ";", "'", "`", ",", ".", "/", "Caps Lock"]);
        for (var i = 0; i < 12; i++)
        {
            keys.Add(new($"F{i + 1}", 0x20003au + (uint)i));
        }
        Add(0x46, ["Print Screen", "Scroll Lock", "Pause", "Insert", "Home", "Page Up",
            "Delete", "End", "Page Down", "→", "←", "↓", "↑", "Num Lock",
            "数字键盘 /", "数字键盘 *", "数字键盘 -", "数字键盘 +", "数字键盘 Enter",
            "数字键盘 1", "数字键盘 2", "数字键盘 3", "数字键盘 4", "数字键盘 5", "数字键盘 6",
            "数字键盘 7", "数字键盘 8", "数字键盘 9", "数字键盘 0", "数字键盘 .",
            "非美式 \\", "应用菜单", "键盘电源", "数字键盘 ="]);
        for (var i = 0; i < 12; i++)
        {
            keys.Add(new($"F{i + 13}", 0x200068u + (uint)i));
        }
        string[] modifiers = ["左 Ctrl", "左 Shift", "左 Alt", "左 Win", "右 Ctrl", "右 Shift", "右 Alt", "右 Win"];
        for (var i = 0; i < modifiers.Length; i++)
        {
            keys.Add(new(modifiers[i], 0x200000u | (1u << (8 + i))));
        }
        return keys;

        void Add(uint start, string[] names)
        {
            for (var i = 0; i < names.Length; i++)
            {
                keys.Add(new(names[i], 0x200000u | (start + (uint)i)));
            }
        }
    }
}
