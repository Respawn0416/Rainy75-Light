using System.IO;

namespace Rainy75.Core;

public sealed record LegacyProfileConfiguration(
    LegacyLightingSettings Lighting, LegacySystemSettings SystemSettings,
    uint[] Main, uint[]? Fn, int[] PhysicalSlots, byte[]? CustomColors, LegacyMacroStep[][]? Macros);

public sealed partial class LegacyKeyboardProtocol
{
    private sealed record ConfigurationGroup(ConfigurationBlock[] Blocks, bool Transactional);

    public async Task<LegacyKeyboardSnapshot> ApplyProfileAsync(
        LegacyKeyboardSnapshot snapshot, LegacyProfileConfiguration profile, CancellationToken cancellationToken)
    {
        var groups = new List<ConfigurationGroup>(4);
        var beforeSettings = await ReadSettingsAsync(cancellationToken).ConfigureAwait(false);
        var settings = (byte[])beforeSettings.Clone();
        profile.Lighting.Write(settings);
        profile.SystemSettings.Write(settings);

        var colors = snapshot.CustomColors;
        if (profile.CustomColors is { } desired)
        {
            if (desired.Length != ColorTableLength)
            {
                throw new ArgumentException("配置的 RGB 表长度无效。");
            }
            var before = await ReadBlockAsync(0x0a, ColorTableLength, cancellationToken).ConfigureAwait(false);
            colors = desired;
            groups.Add(new([new(0x0a, 0x0b, before, desired)], false));
        }

        var macroData = snapshot.MacroData;
        if (profile.Macros is { } macros && snapshot.MacroCapacity > 0)
        {
            macroData = LegacyMacros.Encode(macros, snapshot.MacroCapacity);
            var block = await PrepareMacroWriteAsync(macroData, snapshot.MacroCapacity, cancellationToken)
                .ConfigureAwait(false);
            groups.Add(new([block], true));
        }
        else if (profile.Macros is { Length: > 0 })
        {
            throw new ArgumentException("当前设备没有提供板载宏容量。");
        }

        var beforeMain = await ReadBlockAsync(0x08, MapLength, cancellationToken).ConfigureAwait(false);
        var beforeFn = await ReadBlockAsync(0x26, MapLength, cancellationToken).ConfigureAwait(false);
        var main = DecodeKeymap(beforeMain);
        var fn = DecodeKeymap(beforeFn);
        foreach (var slot in profile.PhysicalSlots)
        {
            main[slot] = profile.Main[slot];
            if (profile.Fn is { } requestedFn)
            {
                fn[slot] = requestedFn[slot];
            }
        }
        var bindings = main.Concat(fn).Where(LegacyMacros.IsBinding).ToArray();
        if (bindings.Length != 0)
        {
            if (profile.Macros is null && snapshot.MacroCapacity > 0)
            {
                macroData = await ReadMacroDataAsync(snapshot.MacroCapacity, cancellationToken).ConfigureAwait(false);
            }
            var count = LegacyMacros.Decode(macroData, snapshot.MacroCapacity).Length;
            if (bindings.Any(code => LegacyMacros.BindingIndex(code) >= count))
            {
                throw new ArgumentException("键位引用了不在此配置或板载宏库中的宏。");
            }
        }

        groups.Add(new([new(0x08, 0x09, beforeMain, EncodeKeymap(main)), new(0x26, 0x27, beforeFn, EncodeKeymap(fn))], true));
        groups.Add(new([new(0x05, 0x06, beforeSettings, settings)], true));

        cancellationToken.ThrowIfCancellationRequested();
        var committed = new Stack<ConfigurationGroup>();
        try
        {
            foreach (var group in groups.Where(item => item.Blocks.Any(block => !block.Before.AsSpan().SequenceEqual(block.Desired))))
            {
                await ApplyBlocksAsync(group.Blocks, group.Transactional, CancellationToken.None).ConfigureAwait(false);
                committed.Push(group);
            }
        }
        catch (Exception error) when (IsTransferError(error))
        {
            var failures = new List<Exception> { error };
            while (committed.TryPop(out var group))
            {
                try
                {
                    await WriteAndVerifyAsync(group.Blocks, group.Transactional, restore: true, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (Exception restoreError) when (IsTransferError(restoreError))
                {
                    failures.Add(restoreError);
                }
            }
            if (failures.Count > 1)
            {
                throw new IOException("配置写入中断，有数据块未能确认恢复。", new AggregateException(failures));
            }
            throw;
        }

        return snapshot with
        {
            Settings = settings, KeyAssignments = main, FnAssignments = fn,
            CustomColors = colors, MacroData = macroData
        };
    }
}
