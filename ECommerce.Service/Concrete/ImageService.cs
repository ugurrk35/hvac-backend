using ECommerce.Domain.Entity;
using ECommerce.Domain.Interfaces;
using ECommerce.Service.Abstract;
using ECommerce.Service.Concrete.Base;
using ECommerce.Service.Dtos.ImageDtos;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ECommerce.Service.Concrete
{
    public class ImageService : Service<Image>, IImageService
    {
        private static readonly SemaphoreSlim ImageProcessingSlots = new(1, 1);
        private readonly IImageRepository _imageRepository;
        private readonly ILogger<ImageService> _logger;
        private readonly string _uploadPath;
        private readonly IUnitOfWork _unitOfWork;


        public ImageService(IImageRepository imageRepository, IUnitOfWork unitOfWork,ILogger<ImageService> logger)
            : this(imageRepository, unitOfWork, logger, Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", "images")) { }

        public ImageService(IImageRepository imageRepository, IUnitOfWork unitOfWork, ILogger<ImageService> logger, string uploadPath)
            : base(imageRepository, unitOfWork)
        {
            _imageRepository = imageRepository;
            _logger = logger;
            _uploadPath = Path.GetFullPath(uploadPath);

            if (!Directory.Exists(_uploadPath))
            {
                Directory.CreateDirectory(_uploadPath);
            }
        }

        // Override base methods if needed
        public override async Task DeleteAsync(Image entity)
        {
            try
            {
                if (await _imageRepository.IsImageInUseAsync(entity.Id))
                    throw new InvalidOperationException("Gorsel kullanildigi icin silinemez.");
                // Fiziksel dosyayı sil
                var filePath = Path.Combine(_uploadPath, Path.GetFileName(entity.Url));
                if (File.Exists(filePath))
                {
                    File.Delete(filePath);
                }

                await base.DeleteAsync(entity);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting image with id {ImageId}", entity.Id);
                throw;
            }
        }

        public override async Task SoftDeleteAsync(Image entity)
        {
            // Soft delete işleminde dosyayı silmiyoruz, sadece entity'i soft delete yapıyoruz
            await base.SoftDeleteAsync(entity);
        }

        // Custom methods
        public async Task<Image> UploadImageAsync(IFormFile file, string title, string altText = null, string caption = null)
        {
            if (file == null || file.Length <= 0 || file.Length > SafeImageCodec.MaxUploadBytes)
                throw new ArgumentException("Image file must be between 1 byte and 5 MB");

            var expectedFormat = SafeImageCodec.FormatForExtension(Path.GetExtension(file.FileName));
            await ImageProcessingSlots.WaitAsync();
            try
            {
                await using var input = file.OpenReadStream();
                var bytes = await SafeImageCodec.ReadBoundedAsync(input, SafeImageCodec.MaxUploadBytes);
                using var image = SafeImageCodec.Decode(bytes, expectedFormat, out var format);
                var extension = SafeImageCodec.ExtensionForFormat(format);
                var encoded = SafeImageCodec.Encode(image, format, 90);

                var imageEntity = new Image
                {
                    Title = title,
                    AltText = altText,
                    Caption = caption,
                    Width = image.Width,
                    Height = image.Height,
                    FileExtension = extension,
                    SizeInBytes = encoded.Length,
                    UploadedAt = DateTime.UtcNow
                };
                return await SaveNewImageAsync(imageEntity, encoded);
            }
            finally { ImageProcessingSlots.Release(); }
        }

        private async Task<Image> SaveNewImageAsync(Image entity, byte[] bytes)
        {
            var name = Guid.NewGuid().ToString("N") + entity.FileExtension;
            var path = Path.Combine(_uploadPath, name);
            entity.Url = "/uploads/images/" + name;
            var created = false;
            try
            {
                await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    created = true;
                    await output.WriteAsync(bytes);
                }
                return await AddAsync(entity);
            }
            catch
            {
                if (created) File.Delete(path);
                throw;
            }
        }

        private string? FindStoredFile(Image entity)
        {
            var name = Path.GetFileName(entity.Url);
            if (string.IsNullOrWhiteSpace(name)) return null;
            _ = SafeImageCodec.FormatForExtension(Path.GetExtension(name));
            var path = Path.Combine(_uploadPath, name);
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
            return path;
        }

        public async Task<IEnumerable<Image>> GetImagesByExtensionAsync(string extension)
        {
            return await _imageRepository.GetImagesByExtensionAsync(extension);
        }

        public async Task<IEnumerable<Image>> GetImagesBySizeRangeAsync(int minSize, int maxSize)
        {
            return await _imageRepository.GetImagesBySizeRangeAsync(minSize, maxSize);
        }

        public async Task<Image> GetImageByUrlAsync(string url)
        {
            return await _imageRepository.GetImageByUrlAsync(url);
        }

        public async Task<IEnumerable<Image>> GetImagesUploadedAfterAsync(DateTime uploadDate)
        {
            return await _imageRepository.GetImagesUploadedAfterAsync(uploadDate);
        }

        public async Task<IEnumerable<Image>> GetImagesByDimensionsAsync(int width, int height)
        {
            return await _imageRepository.GetImagesByDimensionsAsync(width, height);
        }

        public async Task<long> GetTotalImagesSizeAsync()
        {
            return await _imageRepository.GetTotalImagesSizeAsync();
        }

        public async Task<IEnumerable<Image>> GetUnusedImagesAsync()
        {
            return await _imageRepository.GetUnusedImagesAsync();
        }

        public async Task<bool> DeleteUnusedImagesAsync()
        {
            try
            {
                var unusedImages = await GetUnusedImagesAsync();

                foreach (var image in unusedImages)
                {
                    await DeleteAsync(image);
                }

                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting unused images");
                return false;
            }
        }

        public async Task<IEnumerable<Image>> GetImagesByProductIdAsync(int productId)
        {
            return await _imageRepository.GetImagesByProductIdAsync(productId);
        }

        public async Task<bool> IsImageInUseAsync(int imageId)
        {
            return await _imageRepository.IsImageInUseAsync(imageId);
        }

        public async Task<bool> OptimizeImageAsync(int imageId)
        {
            await ImageProcessingSlots.WaitAsync();
            try
            {
                var entity = await GetByIdAsync(imageId);
                if (entity == null) return false;
                var path = FindStoredFile(entity);
                if (path == null) return false;

                var targetFormat = SafeImageCodec.FormatForExtension(Path.GetExtension(path));
                byte[] source;
                await using (var input = File.OpenRead(path))
                    source = await SafeImageCodec.ReadBoundedAsync(input, SafeImageCodec.MaxStoredBytes);
                // Older versions sometimes saved JPEG bytes behind PNG/WebP filenames.
                // Decode the real format and repair it without changing the existing URL.
                using var image = SafeImageCodec.Decode(source, null, out var actualFormat);
                var encoded = SafeImageCodec.Encode(image, targetFormat, 85);
                if (encoded.Length >= source.Length && targetFormat == actualFormat) return true;

                var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                var backup = path + "." + Guid.NewGuid().ToString("N") + ".bak";
                var originalSize = entity.SizeInBytes;
                var originalWidth = entity.Width;
                var originalHeight = entity.Height;
                var originalExtension = entity.FileExtension;
                var replaced = false;
                try
                {
                    await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                        await output.WriteAsync(encoded);
                    File.Replace(temporary, path, backup);
                    replaced = true;
                    entity.SizeInBytes = encoded.Length;
                    entity.Width = image.Width;
                    entity.Height = image.Height;
                    entity.FileExtension = Path.GetExtension(path).ToLowerInvariant();
                    await UpdateAsync(entity);
                }
                catch
                {
                    if (replaced && File.Exists(backup))
                        File.Move(backup, path, overwrite: true);
                    entity.SizeInBytes = originalSize;
                    entity.Width = originalWidth;
                    entity.Height = originalHeight;
                    entity.FileExtension = originalExtension;
                    throw;
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
                // Database and file are now committed. Backup cleanup failure must not roll back a successful update.
                try { if (File.Exists(backup)) File.Delete(backup); }
                catch (IOException) { _logger.LogWarning("Could not clean up optimized image backup for {ImageId}", imageId); }
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error optimizing image with id {ImageId}", imageId);
                return false;
            }
            finally { ImageProcessingSlots.Release(); }
        }

        public async Task<Image> ResizeImageAsync(int imageId, int newWidth, int newHeight)
        {
            SafeImageCodec.ValidateDimensions(newWidth, newHeight);
            await ImageProcessingSlots.WaitAsync();
            try
            {
                var entity = await GetByIdAsync(imageId);
                if (entity == null) return null;
                var path = FindStoredFile(entity);
                if (path == null) return null;
                var format = SafeImageCodec.FormatForExtension(Path.GetExtension(path));
                byte[] source;
                await using (var input = File.OpenRead(path))
                    source = await SafeImageCodec.ReadBoundedAsync(input, SafeImageCodec.MaxStoredBytes);
                using var image = SafeImageCodec.Decode(source, null, out _);
                using var resized = SafeImageCodec.Resize(image, newWidth, newHeight);
                var encoded = SafeImageCodec.Encode(resized, format, 90);

                return await SaveNewImageAsync(new Image
                {
                    Title = entity.Title + " (Resized)",
                    AltText = entity.AltText,
                    Caption = entity.Caption,
                    Width = resized.Width,
                    Height = resized.Height,
                    FileExtension = SafeImageCodec.ExtensionForFormat(format),
                    SizeInBytes = encoded.Length,
                    UploadedAt = DateTime.UtcNow
                }, encoded);
            }
            finally { ImageProcessingSlots.Release(); }
        }

        public async Task<Image> UpdateImageAsync(UpdateImageDto dto)
        {
            var image = await GetByIdAsync(dto.Id);
            if (image == null) throw new Exception("Image not found");
            image.Title = dto.Title ?? image.Title;
            image.AltText = dto.AltText ?? image.AltText;
            image.Caption = dto.Caption ?? image.Caption;
            image.Url = dto.Url ?? image.Url;
            await UpdateAsync(image);
            return image;
        }

        public async Task<IEnumerable<Image>> SearchImagesAsync(string searchTerm)
        {
            var all = await GetAllAsync();
            return all.Where(img =>
                (!string.IsNullOrEmpty(img.Title) && img.Title.Contains(searchTerm, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(img.AltText) && img.AltText.Contains(searchTerm, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(img.Caption) && img.Caption.Contains(searchTerm, StringComparison.OrdinalIgnoreCase))
            );
        }
    }
}
