using WolvenKit.RED4.CR2W;
using Xunit;
using static WolvenKit.RED4.Types.Enums;

namespace Wolvenkit.Test.Common;

/// <summary>
/// The import settings of a new texture, guessed from its file name (the game's names as examples).
/// </summary>
public class TextureNameGuessTests
{
    [Theory]
    [InlineData("t0_000_mba_cyber__full_decal_n01", GpuWrapApieTextureGroup.TEXG_Generic_Normal)]
    [InlineData("flower_rose_a_nrm", GpuWrapApieTextureGroup.TEXG_Generic_Normal)]
    [InlineData("Jacket_N", GpuWrapApieTextureGroup.TEXG_Generic_Normal)]
    [InlineData("jacket_r01", GpuWrapApieTextureGroup.TEXG_Generic_Grayscale)]
    [InlineData("jacket_rm", GpuWrapApieTextureGroup.TEXG_Generic_Grayscale)]
    [InlineData("hh_052_wa__clair_cap_mask", GpuWrapApieTextureGroup.TEXG_Generic_Grayscale)]
    [InlineData("blue_glass_roughness", GpuWrapApieTextureGroup.TEXG_Generic_Grayscale)]
    [InlineData("i1_003_mf_full__dex_ao01", GpuWrapApieTextureGroup.TEXG_Generic_Grayscale)]
    [InlineData("t2_001_wa_jacket__evelyn_coat_fur_alpha", GpuWrapApieTextureGroup.TEXG_Generic_Grayscale)]
    [InlineData("vehicle_visual_customization_color_masks", GpuWrapApieTextureGroup.TEXG_Generic_Color)]
    [InlineData("12x9_samurai_mask_1024_g_warm", GpuWrapApieTextureGroup.TEXG_Generic_Color)]
    [InlineData("hexa_uniform", GpuWrapApieTextureGroup.TEXG_Generic_Color)]
    [InlineData("jacket_d01", GpuWrapApieTextureGroup.TEXG_Generic_Color)]
    public void TextureGroup_FromTheName(string fileName, GpuWrapApieTextureGroup expected) =>
        Assert.Equal(expected, CommonFunctions.GetTextureGroupFromFileName(fileName));

    [Theory]
    [InlineData("a0_006_ma__launcher_shells_decals_all_d01", true)]
    [InlineData("t0_000_mba_cyber__full_decal_n01", false)]
    [InlineData("jacket_decal_r01", false)]
    [InlineData("jacket_d01", false)]
    public void PremultiplyAlpha_FromTheName(string fileName, bool expected) =>
        Assert.Equal(expected, CommonFunctions.ShouldPremultiplyAlpha(fileName));
}
