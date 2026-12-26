namespace ArkAdmin.Game;

internal static class ConsoleSender
{
    // t.MaxFPS is a standard UE console variable. The '?' suffix requests help if a person presses Enter.
    // The probe is never submitted. An ordinary chat field cannot complete t.MaxF into t.MaxFPS.
    private const string Prefix = "t.MaxF";
    private const string Complete = "t.MaxFPS";
    private const string Suffix = " ?";

    public static async Task SendAsync(GameWindow target, int toggleKey, string command, CancellationToken token, Action? beforeSubmit = null)
    {
        // The named handle lives for this entire asynchronous send, even across thread switches.
        using var inputSlot = new Mutex(false, $@"Local\ArkAscendedAdmin.Input.{target.Handle:X}", out bool available);
        if (!available) throw new InvalidOperationException("另一个工具窗口正在向此游戏输入指令，请稍后重试。");
        await target.ActivateAsync(token);
        await Task.Run(async () =>
        {
            var keyboard = new GameKeyboard(target, token);
            var line = ConsoleLine.Locate(target, token);
            if (line is null)
            {
                keyboard.Key(toggleKey);
                for (int i = 0; i < 12 && line is null; i++)
                {
                    await Task.Delay(90, token);
                    line = ConsoleLine.Locate(target, token);
                }
            }
            if (line is null)
                throw new InvalidOperationException("没有识别到游戏控制台。请进入地图，开启「控制台访问」，核对工具与游戏的切换按键。全屏捕获不可用时可使用无边框窗口。");
            await VerifyAndClearAsync(target, keyboard, line, toggleKey, token);
            target.CheckFocus(token);
            beforeSubmit?.Invoke();
            keyboard.Text(command, enter: true);
        }, token);
    }

    private static async Task VerifyAndClearAsync(GameWindow target, GameKeyboard keyboard, ConsoleLine line, int toggleKey, CancellationToken token)
    {
        var empty = line.Read(target, token);
        int first = Array.FindIndex(empty, n => n > 0);
        int last = Array.FindLastIndex(empty, n => n > 0);
        if (first < 0 || last - first > Math.Max(18, line.Region.Height / 2))
            throw new InvalidOperationException("请清空控制台里尚未提交的文字，再重试。");

        keyboard.Key(0x23); // End also releases the console's initial key-capture state.
        var shortSample = await SampleAsync(Prefix + Suffix);
        var fullSample = await SampleAsync(Complete + Suffix);
        int distinction = ConsoleLine.Difference(shortSample, fullSample);
        if (distinction < 15 || ConsoleLine.Difference(empty, fullSample) < 38)
            throw new InvalidOperationException("游戏输入栏没有显示测试文字。请检查键盘输入和控制台设置后重试。");

        keyboard.Text(Prefix);
        await Task.Delay(90, token);
        keyboard.Key(toggleKey == 0x09 ? 0x28 : 0x09);
        keyboard.Key(0x23);
        keyboard.Text(Suffix);
        bool verified = await WaitForAsync(sample =>
            ConsoleLine.Difference(fullSample, sample) <= Math.Max(6, distinction * 0.34) &&
            ConsoleLine.Difference(shortSample, sample) > distinction * 0.62);
        if (!verified)
        {
            // Only the harmless probe has been typed. Never press Enter on failure.
            throw new InvalidOperationException("未确认游戏控制台的自动补全。请清空输入栏，使用游戏键盘设置中的「切换控制台」后重试。");
        }

        // Escape with a nonempty UE input line clears the entire edit buffer, including any old characters.
        keyboard.Key(0x1B);
        if (!await WaitForAsync(sample => ConsoleLine.Difference(empty, sample) <= Math.Max(9, distinction * 0.22)) ||
            ConsoleLine.Locate(target, token)?.Region != line.Region)
            throw new InvalidOperationException("控制台输入栏未恢复为空。请清空后重试。");

        async Task<int[]> SampleAsync(string text)
        {
            keyboard.Text(text);
            if (!await WaitForAsync(sample => ConsoleLine.Difference(empty, sample) > 32))
                throw new InvalidOperationException("控制台没有响应输入。请检查按键设置，清空输入栏后重试。");
            await Task.Delay(80, token);
            var sample = line.Read(target, token);
            // In the classic UE console, Escape clears a nonempty line and resets autocomplete.
            keyboard.Key(0x1B);
            if (!await WaitForAsync(value => ConsoleLine.Difference(empty, value) <= 12))
                throw new InvalidOperationException("控制台文字未清空。请重试。");
            return sample;
        }

        async Task<bool> WaitForAsync(Func<int[], bool> predicate)
        {
            for (int i = 0; i < 12; i++)
            {
                await Task.Delay(65, token);
                if (predicate(line.Read(target, token))) return true;
            }
            return false;
        }
    }
}
