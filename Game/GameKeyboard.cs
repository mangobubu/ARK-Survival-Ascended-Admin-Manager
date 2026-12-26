using System.Runtime.InteropServices;

namespace ArkAdmin.Game;

internal sealed class GameKeyboard(GameWindow target, CancellationToken token)
{
    // INPUT is 40 bytes on win-x64; the native union starts after the aligned type field.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
    }

    [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] private static extern uint MapVirtualKey(uint key, uint type);

    private static void Pair(Span<Input> inputs, ushort vk, ushort scan, uint flags)
    {
        inputs[0] = new() { Type = 1, Key = vk, Scan = scan, Flags = flags };
        inputs[1] = new() { Type = 1, Key = vk, Scan = scan, Flags = flags | 2 };
    }

    private static void EncodeKey(Span<Input> inputs, int vk)
    {
        uint scan = MapVirtualKey((uint)vk, 4);
        uint extended = (scan & 0xFF00) == 0xE000 ? 1u : 0;
        Pair(inputs, (ushort)vk, (ushort)(scan & 255), extended);
    }

    public void Key(int vk)
    {
        var inputs = new Input[2];
        EncodeKey(inputs, vk);
        Send(inputs);
    }

    public void Text(string text, bool enter = false)
    {
        var inputs = new Input[text.Length * 2 + (enter ? 2 : 0)];
        for (int i = 0; i < text.Length; i++) Pair(inputs.AsSpan(i * 2), 0, text[i], 4);
        if (enter) EncodeKey(inputs.AsSpan(text.Length * 2), 0x0D);
        Send(inputs);
    }

    private void Send(Input[] inputs)
    {
        try
        {
            target.CheckFocus(token);
            if (new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }.Any(vk => GetAsyncKeyState(vk) < 0))
                throw new InvalidOperationException("请松开 Shift、Ctrl、Alt 和 Windows 键后重试。");
            if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) != inputs.Length)
                throw new InvalidOperationException("Windows 未完整传递键盘输入。请核对游戏控制台，确认两个程序以相同权限运行后再操作。");
        }
        finally { Array.Clear(inputs); }
    }

    [DllImport("user32", EntryPoint = "SendInput", SetLastError = true)]
    private static extern uint SendInput(uint count, [In] Input[] inputs, int size);
}
