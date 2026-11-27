using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rainy75.Core;

namespace Rainy75.Core.Tests;

[TestClass]
public sealed class LegacyMacroTests
{
    [TestMethod]
    public void DecodeIgnoresUninitializedVendorPaddingAndPreservesSteps()
    {
        var recorded = Convert.FromHexString("AA551E000100315F32365F30325F33311200020034393200840132000501");
        var macros = LegacyMacros.Decode(recorded, 3072);
        CollectionAssert.AreEqual(new[]
        {
            new LegacyMacroStep(50, 4, 1, true),
            new LegacyMacroStep(50, 5, 1, false)
        }, macros[0]);
        var encoded = LegacyMacros.Encode(macros, 3072);
        CollectionAssert.AreEqual(macros[0], LegacyMacros.Decode(encoded, 3072)[0]);
        Assert.AreEqual(recorded.Length, encoded.Length);
        CollectionAssert.AreEqual(new byte[10], encoded[6..16]);
    }

    [TestMethod]
    public void MultipleMacrosKeepIndependentOffsetsAndPlaybackParameters()
    {
        LegacyMacroStep[][] macros = [[new(0, 0, 4, true), new(17, 0, 4, false)], [new(950, 1, 2, true)]];
        var encoded = LegacyMacros.Encode(macros, 3072);
        var roundtrip = LegacyMacros.Decode(encoded, 3072);
        CollectionAssert.AreEqual(macros[0], roundtrip[0]);
        CollectionAssert.AreEqual(macros[1], roundtrip[1]);
        Assert.AreEqual(0x700101u, LegacyMacros.Bind(1, 1));
        Assert.AreEqual(0x710307u, LegacyMacros.Bind(3, 4, 7));
        Assert.AreEqual(3, LegacyMacros.BindingIndex(0x710307));
        Assert.IsTrue(LegacyMacros.IsBinding(0x710307));
        Assert.ThrowsExactly<ArgumentException>(() => LegacyMacros.Encode(macros, encoded.Length - 1));
        encoded[16] = 0;
        Assert.ThrowsExactly<InvalidDataException>(() => LegacyMacros.Decode(encoded, 3072));
    }
}
