using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using WolvenKit.Common.Conversion;
using WolvenKit.RED4.Archive.CR2W;
using WolvenKit.RED4.Archive.IO;
using WolvenKit.RED4.CR2W.JSON;
using WolvenKit.RED4.Types;
using Xunit;

namespace WolvenKit.UnitTests;

public class CVariantTests
{
    [Theory]
    [InlineData("Bool")]
    [InlineData("Float")]
    [InlineData("CName")]
    [InlineData("NodeRef")]
    [InlineData("handle:ISerializable")]
    public void EmptyTypedVariant_RoundTripsThroughJson(string redTypeName)
    {
        var original = new CVariant { TypeName = redTypeName };

        var json = RedJsonSerializer.Serialize(original);
        using (var doc = JsonDocument.Parse(json))
        {
            Assert.Equal(redTypeName, doc.RootElement.GetProperty("$type").GetString());
            Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("Value").ValueKind);
        }

        var deserialized = RedJsonSerializer.Deserialize<CVariant>(json);
        Assert.NotNull(deserialized);
        Assert.Null(deserialized.Value);
        Assert.Equal(redTypeName, deserialized.TypeName);
        Assert.Equal(original, deserialized);

        var withoutValue = RedJsonSerializer.Deserialize<CVariant>($$"""{"$type":"{{redTypeName}}"}""");
        Assert.NotNull(withoutValue);
        Assert.Null(withoutValue.Value);
        Assert.Equal(redTypeName, withoutValue.TypeName);
    }

    [Fact]
    public void UntypedEmptyVariant_SerializesAsNull_AndRejectsEmptyObject()
    {
        var json = RedJsonSerializer.Serialize(new CVariant());
        Assert.Equal("null", json);

        Assert.Null(RedJsonSerializer.Deserialize<CVariant>(json));
        Assert.Throws<JsonException>(() => RedJsonSerializer.Deserialize<CVariant>("{}"));
    }

    [Fact]
    public void PopulatedVariants_PreserveExistingJsonBehavior()
    {
        var boolVariant = new CVariant { Value = (CBool)true };
        var boolRoundTrip = RedJsonSerializer.Deserialize<CVariant>(RedJsonSerializer.Serialize(boolVariant));
        Assert.NotNull(boolRoundTrip);
        Assert.Equal((CBool)true, boolRoundTrip.Value);
        Assert.Equal("Bool", boolRoundTrip.TypeName);

        var nullHandleVariant = new CVariant { Value = new CHandle<ISerializable>() };
        var nullHandleJson = RedJsonSerializer.Serialize(nullHandleVariant);
        Assert.Contains("HandleRefId", nullHandleJson);

        var nullHandleRoundTrip = RedJsonSerializer.Deserialize<CVariant>(nullHandleJson);
        Assert.NotNull(nullHandleRoundTrip);
        Assert.IsType<CHandle<ISerializable>>(nullHandleRoundTrip.Value);

        var legacyEmptyHandle = RedJsonSerializer.Deserialize<CVariant>("""{"$type":"handle:ISerializable","Value":{}}""");
        Assert.NotNull(legacyEmptyHandle);
        Assert.IsType<CHandle<ISerializable>>(legacyEmptyHandle.Value);
    }

    [Fact]
    public void EmptyVariantsInCR2W_RoundTripByteIdenticallyThroughBinaryAndJson()
    {
        var root = new AIArgumentMapping
        {
            ParameterizationType = Enums.AIParameterizationType.CustomValue,
            CustomTypeName = "Bool",
            DefaultValue = new CVariant { TypeName = "Bool" },
            PrefixValue = new CHandle<AIArgumentMapping>(new AIArgumentMapping
            {
                ParameterizationType = Enums.AIParameterizationType.CustomValue,
                CustomTypeName = "handle:ISerializable",
                DefaultValue = new CVariant { TypeName = "handle:ISerializable" },
                PrefixValue = new CHandle<AIArgumentMapping>(new AIArgumentMapping
                {
                    ParameterizationType = Enums.AIParameterizationType.CustomValue,
                    CustomTypeName = "Float",
                    DefaultValue = new CVariant(),
                    PrefixValue = new CHandle<AIArgumentMapping>(new AIArgumentMapping
                    {
                        ParameterizationType = Enums.AIParameterizationType.CustomValue,
                        CustomTypeName = "Bool",
                        DefaultValue = new CVariant { Value = (CBool)true },
                        PrefixValue = new CHandle<AIArgumentMapping>(new AIArgumentMapping
                        {
                            ParameterizationType = Enums.AIParameterizationType.CustomValue,
                            CustomTypeName = "handle:ISerializable",
                            DefaultValue = new CVariant { Value = new CHandle<ISerializable>(new AIArgumentMapping()) }
                        })
                    })
                })
            })
        };

        var originalBytes = WriteCr2w(new CR2WFile { RootChunk = root });

        var fromBinary = ReadCr2w(originalBytes);
        var binRoot = Assert.IsType<AIArgumentMapping>(fromBinary.RootChunk);
        Assert.Null(binRoot.DefaultValue.Value);
        Assert.Equal("Bool", binRoot.DefaultValue.TypeName);

        var binEmptyHandle = Assert.IsType<AIArgumentMapping>(binRoot.PrefixValue.Chunk);
        Assert.Null(binEmptyHandle.DefaultValue.Value);
        Assert.Equal("handle:ISerializable", binEmptyHandle.DefaultValue.TypeName);

        var binDefault = Assert.IsType<AIArgumentMapping>(binEmptyHandle.PrefixValue.Chunk);
        Assert.Null(binDefault.DefaultValue.Value);
        Assert.Null(binDefault.DefaultValue.TypeName);

        var binBool = Assert.IsType<AIArgumentMapping>(binDefault.PrefixValue.Chunk);
        Assert.Equal((CBool)true, binBool.DefaultValue.Value);
        Assert.Equal("Bool", binBool.DefaultValue.TypeName);

        var binPopulatedHandle = Assert.IsType<AIArgumentMapping>(binBool.PrefixValue.Chunk);
        Assert.IsType<CHandle<ISerializable>>(binPopulatedHandle.DefaultValue.Value);

        var json = RedJsonSerializer.Serialize(new RedFileDto(fromBinary));
        var fromJsonDto = RedJsonSerializer.Deserialize<RedFileDto>(json);
        Assert.NotNull(fromJsonDto?.Data);

        var roundTrippedBytes = WriteCr2w(fromJsonDto.Data);
        Assert.Equal(originalBytes, roundTrippedBytes);
    }

    [Fact]
    public void NullDefaultVariantProperty_RoundTripsThroughJsonAndBinary()
    {
        var original = new AIDefTreeVariableComparison
        {
            ReferenceValue = null!
        };

        var originalBytes = WriteCr2w(new CR2WFile { RootChunk = original });
        var fromBinary = ReadCr2w(originalBytes);
        var json = RedJsonSerializer.Serialize(new RedFileDto(fromBinary));
        var fromJsonDto = RedJsonSerializer.Deserialize<RedFileDto>(json);
        Assert.NotNull(fromJsonDto?.Data);

        var roundTrippedBytes = WriteCr2w(fromJsonDto.Data);
        Assert.Equal(originalBytes, roundTrippedBytes);
    }

    [Fact]
    public void VariantEqualityAndTypeName_DistinguishUntypedFromTypedEmpty()
    {
        var untyped = new CVariant();
        var emptyBool = new CVariant { TypeName = "Bool" };
        var emptyBool2 = new CVariant { TypeName = "Bool" };
        var emptyFloat = new CVariant { TypeName = "Float" };
        var falseBool = new CVariant { Value = (CBool)false };

        Assert.Equal(emptyBool, emptyBool2);
        Assert.Equal(emptyBool.GetHashCode(), emptyBool2.GetHashCode());
        Assert.NotEqual(untyped, emptyBool);
        Assert.NotEqual(emptyBool, emptyFloat);
        Assert.NotEqual(emptyBool, falseBool);

        emptyBool.Value = (CBool)true;
        Assert.Equal("Bool", emptyBool.TypeName);
        emptyBool.Value = null;
        Assert.Null(emptyBool.TypeName);
    }

    private static byte[] WriteCr2w(CR2WFile file)
    {
        using var ms = new MemoryStream();
        using (var writer = new CR2WWriter(ms))
        {
            writer.WriteFile(file);
        }

        return ms.ToArray();
    }

    private static CR2WFile ReadCr2w(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes);
        using var reader = new CR2WReader(ms);
        var error = reader.ReadFile(out var file);
        Assert.Equal(EFileReadErrorCodes.NoError, error);
        Assert.NotNull(file);
        return file;
    }
}
