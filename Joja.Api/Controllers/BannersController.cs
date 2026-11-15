using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Joja.Api.Data;
using Joja.Api.Models;
using CloudinaryDotNet;
using CloudinaryDotNet.Actions;

namespace Joja.Api.Controllers
{
    [Microsoft.AspNetCore.Authorization.Authorize]
    public class BannersController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly Cloudinary _cloudinary;
        private readonly IMemoryCache? _cache;
        private const string BannersCacheKey = "BannersCache";
        private static readonly string[] AllowedImageExtensions = { ".jpg", ".jpeg", ".png", ".webp", ".gif" };
        private const long MaxImageSizeBytes = 8 * 1024 * 1024; // 8 MB
        private const long MaxVideoSizeBytes = 50 * 1024 * 1024; // 50 MB

        public BannersController(ApplicationDbContext context, IConfiguration config, IMemoryCache? cache = null)
        {
            _context = context;
            _cache = cache;
            var cloudName = config["Cloudinary:CloudName"] ?? config["Cloudinary__CloudName"];
            var apiKey = config["Cloudinary:ApiKey"] ?? config["Cloudinary__ApiKey"];
            var apiSecret = config["Cloudinary:ApiSecret"] ?? config["Cloudinary__ApiSecret"];
            
            var account = new Account(cloudName, apiKey, apiSecret);
            _cloudinary = new Cloudinary(account);
        }

        private void InvalidateBannersCache()
        {
            _cache?.Remove(BannersCacheKey);
        }

        // GET: Banners
        public async Task<IActionResult> Index()
        {
            return View(await _context.Banners.OrderBy(b => b.DisplayOrder).ToListAsync());
        }

        // GET: Banners/Create
        public IActionResult Create()
        {
            return View();
        }

        // POST: Banners/Create
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(Banner banner, IFormFile? ImageFile, IFormFile? MobileImageFile, IFormFile? VideoFile)
        {
            if (banner == null) banner = new Banner();

            // Sanitize optional Title & Subtitle: treat empty or "." as empty string
            if (string.IsNullOrWhiteSpace(banner.Title) || banner.Title.Trim() == ".")
            {
                banner.Title = string.Empty;
            }
            else
            {
                banner.Title = banner.Title.Trim();
            }

            if (string.IsNullOrWhiteSpace(banner.Subtitle) || banner.Subtitle.Trim() == ".")
            {
                banner.Subtitle = string.Empty;
            }
            else
            {
                banner.Subtitle = banner.Subtitle.Trim();
            }

            // Sanitize LinkUrl: remove accidental leading "#" before "http"
            if (!string.IsNullOrWhiteSpace(banner.LinkUrl))
            {
                var trimmed = banner.LinkUrl.Trim();
                if (trimmed.StartsWith("#http://", StringComparison.OrdinalIgnoreCase) || 
                    trimmed.StartsWith("#https://", StringComparison.OrdinalIgnoreCase))
                {
                    trimmed = trimmed.Substring(1);
                }
                banner.LinkUrl = trimmed;
            }
            else
            {
                banner.LinkUrl = "#";
            }

            // Remove model binding errors for optional fields
            ModelState.Remove(nameof(Banner.Title));
            ModelState.Remove(nameof(Banner.Subtitle));
            ModelState.Remove(nameof(Banner.ImageUrl));
            ModelState.Remove(nameof(Banner.MobileImageUrl));
            ModelState.Remove(nameof(Banner.LinkUrl));

            // Validate Desktop Image
            if (ImageFile != null && ImageFile.Length > 0)
            {
                var ext = Path.GetExtension(ImageFile.FileName).ToLowerInvariant();
                if (!AllowedImageExtensions.Contains(ext))
                {
                    ModelState.AddModelError("ImageFile", "Desktop file must be a valid image (.jpg, .jpeg, .png, .webp).");
                    ModelState.AddModelError("ImageUrl", "Desktop file must be a valid image (.jpg, .jpeg, .png, .webp).");
                }
                if (ImageFile.Length > MaxImageSizeBytes)
                {
                    var msg = $"Desktop image cannot exceed {MaxImageSizeBytes / (1024 * 1024)} MB. (Selected: {(ImageFile.Length / (1024.0 * 1024.0)):0.1} MB)";
                    ModelState.AddModelError("ImageFile", msg);
                    ModelState.AddModelError("ImageUrl", msg);
                }
            }
            else if (VideoFile == null || VideoFile.Length == 0)
            {
                ModelState.AddModelError("ImageFile", "Please upload a desktop banner image.");
                ModelState.AddModelError("ImageUrl", "Please upload a desktop banner image.");
            }

            // Validate Mobile Image
            if (MobileImageFile != null && MobileImageFile.Length > 0)
            {
                var ext = Path.GetExtension(MobileImageFile.FileName).ToLowerInvariant();
                if (!AllowedImageExtensions.Contains(ext))
                {
                    ModelState.AddModelError("MobileImageFile", "Mobile file must be a valid image (.jpg, .jpeg, .png, .webp).");
                    ModelState.AddModelError("MobileImageUrl", "Mobile file must be a valid image (.jpg, .jpeg, .png, .webp).");
                }
                if (MobileImageFile.Length > MaxImageSizeBytes)
                {
                    var msg = $"Mobile image cannot exceed {MaxImageSizeBytes / (1024 * 1024)} MB. (Selected: {(MobileImageFile.Length / (1024.0 * 1024.0)):0.1} MB)";
                    ModelState.AddModelError("MobileImageFile", msg);
                    ModelState.AddModelError("MobileImageUrl", msg);
                }
            }

            // Validate Video
            if (VideoFile != null && VideoFile.Length > 0 && VideoFile.Length > MaxVideoSizeBytes)
            {
                ModelState.AddModelError("VideoFile", $"Video cannot exceed {MaxVideoSizeBytes / (1024 * 1024)} MB.");
            }

            if (!ModelState.IsValid)
            {
                return View(banner);
            }

            try 
            {
                // Upload Desktop Image
                if (ImageFile != null && ImageFile.Length > 0)
                {
                    if (_cloudinary == null) throw new Exception("Cloudinary service is not initialized.");
                    
                    using (var stream = ImageFile.OpenReadStream())
                    {
                        var uploadParams = new ImageUploadParams()
                        {
                            File = new FileDescription(ImageFile.FileName, stream),
                            Folder = "joja/banners/desktop"
                        };
                        var uploadResult = await _cloudinary.UploadAsync(uploadParams);
                        if (uploadResult.Error != null)
                        {
                            ModelState.AddModelError("ImageFile", $"Cloudinary desktop upload failed: {uploadResult.Error.Message}");
                            ModelState.AddModelError("ImageUrl", $"Cloudinary desktop upload failed: {uploadResult.Error.Message}");
                            return View(banner);
                        }
                        banner.ImageUrl = uploadResult.SecureUrl?.ToString();
                    }
                }

                // Upload Mobile Image
                if (MobileImageFile != null && MobileImageFile.Length > 0)
                {
                    if (_cloudinary == null) throw new Exception("Cloudinary service is not initialized.");
                    
                    using (var stream = MobileImageFile.OpenReadStream())
                    {
                        var uploadParams = new ImageUploadParams()
                        {
                            File = new FileDescription(MobileImageFile.FileName, stream),
                            Folder = "joja/banners/mobile"
                        };
                        var uploadResult = await _cloudinary.UploadAsync(uploadParams);
                        if (uploadResult.Error != null)
                        {
                            ModelState.AddModelError("MobileImageFile", $"Cloudinary mobile upload failed: {uploadResult.Error.Message}");
                            ModelState.AddModelError("MobileImageUrl", $"Cloudinary mobile upload failed: {uploadResult.Error.Message}");
                            return View(banner);
                        }
                        banner.MobileImageUrl = uploadResult.SecureUrl?.ToString();
                    }
                }

                // On Create: if mobile image is empty, fall back to desktop image. Never overwrite desktop with mobile.
                if (string.IsNullOrEmpty(banner.MobileImageUrl) && !string.IsNullOrEmpty(banner.ImageUrl))
                {
                    banner.MobileImageUrl = banner.ImageUrl;
                }

                // Upload Video
                if (VideoFile != null && VideoFile.Length > 0)
                {
                    if (_cloudinary == null) throw new Exception("Cloudinary service is not initialized.");
                    
                    using (var stream = VideoFile.OpenReadStream())
                    {
                        var uploadParams = new VideoUploadParams()
                        {
                            File = new FileDescription(VideoFile.FileName, stream),
                            Folder = "joja/banners/videos"
                        };
                        var uploadResult = await _cloudinary.UploadAsync(uploadParams);
                        if (uploadResult.Error != null)
                        {
                            ModelState.AddModelError("VideoFile", $"Cloudinary video upload failed: {uploadResult.Error.Message}");
                            return View(banner);
                        }
                        banner.VideoUrl = uploadResult.SecureUrl?.ToString();
                        banner.BannerType = "Video";
                    }
                }

                if (string.IsNullOrEmpty(banner.ImageUrl))
                {
                    banner.ImageUrl = " ";
                }

                _context.Add(banner);
                await _context.SaveChangesAsync();
                InvalidateBannersCache();
                return RedirectToAction(nameof(Index));
            }
            catch (Exception ex)
            {
                var msg = ex.Message;
                if (ex.InnerException != null) 
                {
                    msg += " | Inner: " + ex.InnerException.Message;
                }
                ModelState.AddModelError("", $"Database Error: {msg}");
                return View(banner);
            }
        }

        // GET: Banners/Edit/5
        public async Task<IActionResult> Edit(int? id)
        {
            if (id == null) return NotFound();

            var banner = await _context.Banners.FindAsync(id);
            if (banner == null) return NotFound();
            return View(banner);
        }

        // POST: Banners/Edit/5
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, Banner banner, IFormFile? ImageFile, IFormFile? MobileImageFile, IFormFile? VideoFile)
        {
            if (banner == null) banner = new Banner();
            if (id != banner.Id) return NotFound();

            var existingBanner = await _context.Banners.FirstOrDefaultAsync(b => b.Id == id);
            if (existingBanner == null) return NotFound();
            
            // Sanitize optional Title & Subtitle: treat empty or "." as empty string
            string sanitizedTitle = string.Empty;
            if (!string.IsNullOrWhiteSpace(banner.Title) && banner.Title.Trim() != ".")
            {
                sanitizedTitle = banner.Title.Trim();
            }

            string sanitizedSubtitle = string.Empty;
            if (!string.IsNullOrWhiteSpace(banner.Subtitle) && banner.Subtitle.Trim() != ".")
            {
                sanitizedSubtitle = banner.Subtitle.Trim();
            }

            // Sanitize LinkUrl: remove accidental leading "#" before "http"
            string sanitizedLinkUrl = "#";
            if (!string.IsNullOrWhiteSpace(banner.LinkUrl))
            {
                var trimmed = banner.LinkUrl.Trim();
                if (trimmed.StartsWith("#http://", StringComparison.OrdinalIgnoreCase) || 
                    trimmed.StartsWith("#https://", StringComparison.OrdinalIgnoreCase))
                {
                    trimmed = trimmed.Substring(1);
                }
                sanitizedLinkUrl = trimmed;
            }

            // Remove model binding errors for optional fields
            ModelState.Remove(nameof(Banner.Title));
            ModelState.Remove(nameof(Banner.Subtitle));
            ModelState.Remove(nameof(Banner.ImageUrl));
            ModelState.Remove(nameof(Banner.MobileImageUrl));
            ModelState.Remove(nameof(Banner.LinkUrl));

            // Validate Desktop Image
            if (ImageFile != null && ImageFile.Length > 0)
            {
                var ext = Path.GetExtension(ImageFile.FileName).ToLowerInvariant();
                if (!AllowedImageExtensions.Contains(ext))
                {
                    ModelState.AddModelError("ImageFile", "Desktop file must be a valid image (.jpg, .jpeg, .png, .webp).");
                    ModelState.AddModelError("ImageUrl", "Desktop file must be a valid image (.jpg, .jpeg, .png, .webp).");
                }
                if (ImageFile.Length > MaxImageSizeBytes)
                {
                    var msg = $"Desktop image cannot exceed {MaxImageSizeBytes / (1024 * 1024)} MB. (Selected: {(ImageFile.Length / (1024.0 * 1024.0)):0.1} MB)";
                    ModelState.AddModelError("ImageFile", msg);
                    ModelState.AddModelError("ImageUrl", msg);
                }
            }

            // Validate Mobile Image
            if (MobileImageFile != null && MobileImageFile.Length > 0)
            {
                var ext = Path.GetExtension(MobileImageFile.FileName).ToLowerInvariant();
                if (!AllowedImageExtensions.Contains(ext))
                {
                    ModelState.AddModelError("MobileImageFile", "Mobile file must be a valid image (.jpg, .jpeg, .png, .webp).");
                    ModelState.AddModelError("MobileImageUrl", "Mobile file must be a valid image (.jpg, .jpeg, .png, .webp).");
                }
                if (MobileImageFile.Length > MaxImageSizeBytes)
                {
                    var msg = $"Mobile image cannot exceed {MaxImageSizeBytes / (1024 * 1024)} MB. (Selected: {(MobileImageFile.Length / (1024.0 * 1024.0)):0.1} MB)";
                    ModelState.AddModelError("MobileImageFile", msg);
                    ModelState.AddModelError("MobileImageUrl", msg);
                }
            }

            // Validate Video
            if (VideoFile != null && VideoFile.Length > 0 && VideoFile.Length > MaxVideoSizeBytes)
            {
                ModelState.AddModelError("VideoFile", $"Video cannot exceed {MaxVideoSizeBytes / (1024 * 1024)} MB.");
            }

            if (!ModelState.IsValid)
            {
                banner.ImageUrl = existingBanner.ImageUrl;
                banner.MobileImageUrl = existingBanner.MobileImageUrl;
                banner.VideoUrl = existingBanner.VideoUrl;
                return View(banner);
            }

            try
            {
                // Desktop Image Upload / Retain
                if (ImageFile != null && ImageFile.Length > 0)
                {
                    if (_cloudinary == null) throw new Exception("Cloudinary service is not initialized.");
                    
                    using (var stream = ImageFile.OpenReadStream())
                    {
                        var uploadParams = new ImageUploadParams()
                        {
                            File = new FileDescription(ImageFile.FileName, stream),
                            Folder = "joja/banners/desktop"
                        };
                        var uploadResult = await _cloudinary.UploadAsync(uploadParams);
                        if (uploadResult.Error != null)
                        {
                            ModelState.AddModelError("ImageFile", $"Cloudinary desktop upload failed: {uploadResult.Error.Message}");
                            ModelState.AddModelError("ImageUrl", $"Cloudinary desktop upload failed: {uploadResult.Error.Message}");
                            banner.ImageUrl = existingBanner.ImageUrl;
                            banner.MobileImageUrl = existingBanner.MobileImageUrl;
                            return View(banner);
                        }
                        existingBanner.ImageUrl = uploadResult.SecureUrl?.ToString();
                    }
                }

                // Mobile Image Upload / Retain
                if (MobileImageFile != null && MobileImageFile.Length > 0)
                {
                    if (_cloudinary == null) throw new Exception("Cloudinary service is not initialized.");
                    
                    using (var stream = MobileImageFile.OpenReadStream())
                    {
                        var uploadParams = new ImageUploadParams()
                        {
                            File = new FileDescription(MobileImageFile.FileName, stream),
                            Folder = "joja/banners/mobile"
                        };
                        var uploadResult = await _cloudinary.UploadAsync(uploadParams);
                        if (uploadResult.Error != null)
                        {
                            ModelState.AddModelError("MobileImageFile", $"Cloudinary mobile upload failed: {uploadResult.Error.Message}");
                            ModelState.AddModelError("MobileImageUrl", $"Cloudinary mobile upload failed: {uploadResult.Error.Message}");
                            banner.ImageUrl = existingBanner.ImageUrl;
                            banner.MobileImageUrl = existingBanner.MobileImageUrl;
                            return View(banner);
                        }
                        existingBanner.MobileImageUrl = uploadResult.SecureUrl?.ToString();
                    }
                }

                // Video Upload / Retain
                if (VideoFile != null && VideoFile.Length > 0)
                {
                    if (_cloudinary == null) throw new Exception("Cloudinary service is not initialized.");
                    
                    using (var stream = VideoFile.OpenReadStream())
                    {
                        var uploadParams = new VideoUploadParams()
                        {
                            File = new FileDescription(VideoFile.FileName, stream),
                            Folder = "joja/banners/videos"
                        };
                        var uploadResult = await _cloudinary.UploadAsync(uploadParams);
                        if (uploadResult.Error != null)
                        {
                            ModelState.AddModelError("VideoFile", $"Cloudinary video upload failed: {uploadResult.Error.Message}");
                            banner.ImageUrl = existingBanner.ImageUrl;
                            banner.MobileImageUrl = existingBanner.MobileImageUrl;
                            return View(banner);
                        }
                        existingBanner.VideoUrl = uploadResult.SecureUrl?.ToString();
                        existingBanner.BannerType = "Video";
                    }
                }

                // Update scalar properties on tracked existingBanner
                existingBanner.Title = sanitizedTitle;
                existingBanner.Subtitle = sanitizedSubtitle;
                existingBanner.LinkUrl = sanitizedLinkUrl;
                existingBanner.DisplayOrder = banner.DisplayOrder;

                if (string.IsNullOrEmpty(existingBanner.ImageUrl))
                {
                    existingBanner.ImageUrl = " ";
                }

                await _context.SaveChangesAsync();
                InvalidateBannersCache();
                return RedirectToAction(nameof(Index));
            }
            catch (Exception ex)
            {
                var msg = ex.Message;
                if (ex.InnerException != null)
                {
                    msg += " | Inner: " + ex.InnerException.Message;
                }
                ModelState.AddModelError("", $"Update Error: {msg}");
                banner.ImageUrl = existingBanner.ImageUrl;
                banner.MobileImageUrl = existingBanner.MobileImageUrl;
                return View(banner);
            }
        }

        // POST: Banners/Delete/5
        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            var banner = await _context.Banners.FindAsync(id);
            if (banner != null)
            {
                _context.Banners.Remove(banner);
                await _context.SaveChangesAsync();
                InvalidateBannersCache();
            }
            return RedirectToAction(nameof(Index));
        }

        // POST: Banners/MoveUp/5
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MoveUp(int id)
        {
            var allBanners = await _context.Banners.OrderBy(b => b.DisplayOrder).ThenBy(b => b.Id).ToListAsync();
            var current = allBanners.FirstOrDefault(b => b.Id == id);
            if (current == null) return NotFound();

            var index = allBanners.IndexOf(current);
            if (index > 0)
            {
                var above = allBanners[index - 1];
                int temp = current.DisplayOrder;
                current.DisplayOrder = above.DisplayOrder;
                above.DisplayOrder = temp;
                if (current.DisplayOrder == above.DisplayOrder)
                {
                    above.DisplayOrder = current.DisplayOrder - 1;
                }
                _context.Update(current);
                _context.Update(above);
                await _context.SaveChangesAsync();
                InvalidateBannersCache();
            }
            return RedirectToAction(nameof(Index));
        }

        // POST: Banners/MoveDown/5
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MoveDown(int id)
        {
            var allBanners = await _context.Banners.OrderBy(b => b.DisplayOrder).ThenBy(b => b.Id).ToListAsync();
            var current = allBanners.FirstOrDefault(b => b.Id == id);
            if (current == null) return NotFound();

            var index = allBanners.IndexOf(current);
            if (index < allBanners.Count - 1)
            {
                var below = allBanners[index + 1];
                int temp = current.DisplayOrder;
                current.DisplayOrder = below.DisplayOrder;
                below.DisplayOrder = temp;
                if (current.DisplayOrder == below.DisplayOrder)
                {
                    below.DisplayOrder = current.DisplayOrder + 1;
                }
                _context.Update(current);
                _context.Update(below);
                await _context.SaveChangesAsync();
                InvalidateBannersCache();
            }
            return RedirectToAction(nameof(Index));
        }

        // POST: Banners/UpdateOrder
        [HttpPost]
        public async Task<IActionResult> UpdateOrder([FromBody] List<int> ids)
        {
            if (ids == null || ids.Count == 0)
                return Json(new { success = false });

            var banners = await _context.Banners.ToListAsync();
            for (int i = 0; i < ids.Count; i++)
            {
                var banner = banners.FirstOrDefault(b => b.Id == ids[i]);
                if (banner != null)
                    banner.DisplayOrder = i + 1;
            }
            await _context.SaveChangesAsync();
            InvalidateBannersCache();
            return Json(new { success = true });
        }
    }
}
