namespace EfTurso.Client.Tests;

public class HranaValueDecodingTests
{
    // Turso Cloud returns BLOB values as UNPADDED base64 (e.g. "AQIDBA" for 4 bytes),
    // while Convert.FromBase64String requires a multiple of 4. Regression for the
    // byte[] concurrency-token conformance failures.
    [Theory]
    [InlineData("AQIDBA", new byte[] { 0x01, 0x02, 0x03, 0x04 })]   // unpadded (as Turso sends it)
    [InlineData("AQIDBA==", new byte[] { 0x01, 0x02, 0x03, 0x04 })] // padded (as we send it)
    [InlineData("AAECAwQ=", new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04 })]
    [InlineData("", new byte[0])]
    public void DecodeValue_Blob_HandlesPaddedAndUnpaddedBase64(string base64, byte[] expected)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(
            $$"""{"type":"blob","base64":"{{base64}}"}""");
        var decoded = HranaHttpClient.DecodeValue(doc.RootElement);
        Assert.Equal(expected, Assert.IsType<byte[]>(decoded));
    }

    [Fact]
    public void PadBase64_LeavesPaddedInputUntouched()
    {
        Assert.Equal("AQIDBA==", HranaHttpClient.PadBase64("AQIDBA=="));
        Assert.Equal("AAECAwQ=", HranaHttpClient.PadBase64("AAECAwQ="));
    }
}
