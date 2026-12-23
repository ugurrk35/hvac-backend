using ECommerce.Domain.Entity;
using ECommerce.Domain.Interfaces;
using ECommerce.Service.Concrete;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SkiaSharp;
using Xunit;

namespace ECommerce.Tests.Images;

public sealed class NativeImageCodecTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "hvac-image-qa-" + Guid.NewGuid().ToString("N"));
    private readonly Mock<IImageRepository> _images = new();
    private readonly Mock<IUnitOfWork> _unit = new();
    private readonly Dictionary<int, Image> _stored = new();
    private readonly ImageService _service;
    public NativeImageCodecTests()
    {
        _images.Setup(r => r.AddAsync(It.IsAny<Image>())).ReturnsAsync((Image entity) =>
        {
            entity.Id = _stored.Count + 1;
            _stored.Add(entity.Id, entity);
            return entity;
        });
        _images.Setup(r => r.GetByIdAsync(It.IsAny<int>())).ReturnsAsync((int id) => _stored.GetValueOrDefault(id)!);
        _unit.Setup(u => u.CompleteAsync()).ReturnsAsync(1);
        _unit.Setup(u => u.CommitAsync()).Returns(Task.CompletedTask);
        _images.Setup(r => r.UpdateAsync(It.IsAny<Image>())).Returns(Task.CompletedTask);
        _service = new ImageService(_images.Object, _unit.Object, NullLogger<ImageService>.Instance, _folder);
    }

    private static byte[] CreateImage(SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(64, 48, SKColorType.Rgba8888, SKAlphaType.Premul);
        bitmap.Erase(SKColors.CornflowerBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 95);
        return data.ToArray();
    }

    private static FormFile Form(byte[] data, string name) => new(new MemoryStream(data), 0, data.Length, "file", name);
    private string LocalPath(Image entity) => Path.Combine(_folder, Path.GetFileName(entity.Url));
    private static void AssertImage(string path, SKEncodedImageFormat format, int width, int height)
    {
        using var codec = SKCodec.Create(path);
        Assert.NotNull(codec);
        Assert.Equal(format, codec.EncodedFormat);
        Assert.Equal(width, codec.Info.Width);
        Assert.Equal(height, codec.Info.Height);
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg, ".jpg")]
    [InlineData(SKEncodedImageFormat.Png, ".png")]
    [InlineData(SKEncodedImageFormat.Webp, ".webp")]
    public async Task UploadAndResizeKeepFormatAndMetadata(SKEncodedImageFormat format, string extension)
    {
        var uploaded = await _service.UploadImageAsync(Form(CreateImage(format), "product" + extension), "Title", "Alt", "Caption");
        Assert.Equal(extension, uploaded.FileExtension);
        Assert.Equal("Alt", uploaded.AltText);
        Assert.Equal("Caption", uploaded.Caption);
        AssertImage(LocalPath(uploaded), format, 64, 48);
        var resized = await _service.ResizeImageAsync(uploaded.Id, 32, 20);
        Assert.Equal(extension, resized.FileExtension);
        Assert.Equal("Alt", resized.AltText);
        Assert.NotEqual(uploaded.Url, resized.Url);
        AssertImage(LocalPath(resized), format, 32, 20);
        Assert.Equal(new FileInfo(LocalPath(resized)).Length, resized.SizeInBytes);
        Assert.True(await _service.OptimizeImageAsync(uploaded.Id));
        AssertImage(LocalPath(uploaded), format, 64, 48);
        Assert.Equal(new FileInfo(LocalPath(uploaded)).Length, uploaded.SizeInBytes);
        Assert.Equal(2, Directory.GetFiles(_folder).Length);
    }

    [Fact]
    public async Task LegacyMislabelledPngIsRepairedAndUrlPreserved()
    {
        var uploaded = await _service.UploadImageAsync(Form(CreateImage(SKEncodedImageFormat.Png), "product.png"), "Title");
        await File.WriteAllBytesAsync(LocalPath(uploaded), CreateImage(SKEncodedImageFormat.Jpeg));
        var url = uploaded.Url;
        Assert.True(await _service.OptimizeImageAsync(uploaded.Id));
        Assert.Equal(url, uploaded.Url);
        AssertImage(LocalPath(uploaded), SKEncodedImageFormat.Png, 64, 48);
        Assert.Equal(new FileInfo(LocalPath(uploaded)).Length, uploaded.SizeInBytes);
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task FailedOptimizeRestoresOriginalBytes()
    {
        var uploaded = await _service.UploadImageAsync(Form(CreateImage(SKEncodedImageFormat.Png), "product.png"), "Title");
        var original = CreateImage(SKEncodedImageFormat.Jpeg);
        await File.WriteAllBytesAsync(LocalPath(uploaded), original);
        _unit.Setup(u => u.CommitAsync()).ThrowsAsync(new InvalidOperationException("mock DB failure"));
        Assert.False(await _service.OptimizeImageAsync(uploaded.Id));
        Assert.Equal(original, await File.ReadAllBytesAsync(LocalPath(uploaded)));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task InvalidInputAndLimitsDoNotCreateFiles()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.UploadImageAsync(Form([1, 2, 3], "invalid.jpg"), "Title"));
        await Assert.ThrowsAsync<ArgumentException>(() => _service.UploadImageAsync(Form(CreateImage(SKEncodedImageFormat.Png), "wrong.jpg"), "Title"));
        await Assert.ThrowsAsync<ArgumentException>(() => _service.UploadImageAsync(Form(new byte[5 * 1024 * 1024 + 1], "large.png"), "Title"));
        await Assert.ThrowsAsync<ArgumentException>(() => _service.ResizeImageAsync(1, 100000, 100000));
        Assert.Empty(Directory.GetFiles(_folder));
        Assert.Empty(_stored);
    }

    [Fact]
    public async Task FailedDatabaseInsertRemovesNewFile()
    {
        _images.Setup(r => r.AddAsync(It.IsAny<Image>())).ThrowsAsync(new InvalidOperationException("mock DB failure"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.UploadImageAsync(Form(CreateImage(SKEncodedImageFormat.Jpeg), "product.jpg"), "Title"));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task OversizedPngHeaderIsRejectedBeforePixelDecode()
    {
        var bytes = CreateImage(SKEncodedImageFormat.Png);
        // A syntactically valid IHDR declaring an excessive size, without allocating huge fixture pixels.
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16, 4), 12001);
        uint crc = 0xffffffff;
        foreach (byte b in bytes.AsSpan(12, 17).ToArray())
        {
            crc ^= b;
            for (int i = 0; i < 8; ++i)
                crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0);
        }
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(29, 4), ~crc);
        await Assert.ThrowsAsync<ArgumentException>(() => _service.UploadImageAsync(Form(bytes, "oversized.png"), "Title"));
        Assert.Empty(Directory.GetFiles(_folder));
        Assert.Empty(_stored);
    }

    public void Dispose()
    {
        foreach (var file in Directory.GetFiles(_folder)) File.Delete(file);
        Directory.Delete(_folder);
    }
}
