using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using SmartMenu.Data;
using SmartMenu.Models;
using SmartMenu.Services;

namespace SmartMenu.Tests;

// Görsel yükleme (bkz. Services/GuvenliResimYukleyici.cs). Veritabanı olarak EF Core'un bellek içi sağlayıcısı
// kullanılır: her test kendi boş veritabanıyla başlar, Postgres gerekmez.
public class GuvenliResimYukleyiciTestleri
{
    private const int KafeId = 1;

    // Dosyaların ilk baytları: format imzası (magic bytes). Geri kalanı önemsiz, 12 bayta tamamlanır.
    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0 };
    private static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0, 0, 0, 0, 0, 0 };
    private static readonly byte[] Webp = "RIFF\0\0\0\0WEBP"u8.ToArray();

    private sealed class SahteOrtam : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "SmartMenu.Tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public string EnvironmentName { get; set; } = "Test";
    }

    private static ApplicationDbContext YeniVeritabani() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static IFormFile Dosya(string ad, byte[] icerik) =>
        new FormFile(new MemoryStream(icerik), 0, icerik.Length, "dosya", ad);

    // Kota hesabı Boyut sütununa bakar; büyük görselleri taklit etmek için gerçek veri yerine sadece Boyut yazılır.
    private static Gorsel KayitliGorsel(int? cafeId, long boyut = 100) => new()
    {
        Id = Guid.NewGuid(),
        IcerikTipi = "image/png",
        Veri = Png,
        Boyut = (int)boyut,
        CafeId = cafeId
    };

    [Theory]
    [InlineData("logo.png", "image/png")]
    [InlineData("urun.jpg", "image/jpeg")]
    [InlineData("urun.webp", "image/webp")]
    public async Task Gecerli_gorsel_kaydedilir_ve_adresi_doner(string ad, string beklenenTip)
    {
        using var db = YeniVeritabani();
        var yukleyici = new GuvenliResimYukleyici(db, new SahteOrtam());
        var icerik = beklenenTip switch { "image/png" => Png, "image/jpeg" => Jpeg, _ => Webp };

        var (basarili, yol, hata) = await yukleyici.YukleAsync(Dosya(ad, icerik), KafeId);

        Assert.True(basarili);
        Assert.Null(hata);

        var gorsel = Assert.Single(db.Gorseller);
        Assert.Equal($"/gorsel/{gorsel.Id}", yol);
        Assert.Equal(beklenenTip, gorsel.IcerikTipi);
        Assert.Equal(KafeId, gorsel.CafeId);
        Assert.Equal(icerik.Length, gorsel.Boyut);
    }

    [Fact]
    public async Task Icerik_tipi_uzantiya_degil_dosyanin_kendisine_gore_belirlenir()
    {
        using var db = YeniVeritabani();
        var yukleyici = new GuvenliResimYukleyici(db, new SahteOrtam());

        // Adı .jpg ama içi PNG.
        var (basarili, _, _) = await yukleyici.YukleAsync(Dosya("foto.jpg", Png), KafeId);

        Assert.True(basarili);
        Assert.Equal("image/png", Assert.Single(db.Gorseller).IcerikTipi);
    }

    [Fact]
    public async Task Gorsel_gibi_adlandirilmis_baska_dosya_reddedilir()
    {
        using var db = YeniVeritabani();
        var yukleyici = new GuvenliResimYukleyici(db, new SahteOrtam());
        var sahteGorsel = "<script>alert(1)</script>"u8.ToArray();

        var (basarili, yol, hata) = await yukleyici.YukleAsync(Dosya("logo.png", sahteGorsel), KafeId);

        Assert.False(basarili);
        Assert.Null(yol);
        Assert.Contains("geçerli bir görsel değil", hata);
        Assert.Empty(db.Gorseller);
    }

    [Theory]
    [InlineData("logo.gif")]
    [InlineData("logo.svg")]
    [InlineData("logo.png.exe")]
    [InlineData("logo")]
    public async Task Izin_verilmeyen_uzanti_reddedilir(string ad)
    {
        using var db = YeniVeritabani();
        var yukleyici = new GuvenliResimYukleyici(db, new SahteOrtam());

        // İçerik geçerli bir PNG olsa bile uzantı uymuyorsa kabul edilmez.
        var (basarili, _, hata) = await yukleyici.YukleAsync(Dosya(ad, Png), KafeId);

        Assert.False(basarili);
        Assert.Contains("JPG, PNG veya WEBP", hata);
        Assert.Empty(db.Gorseller);
    }

    [Fact]
    public async Task Bos_dosya_reddedilir()
    {
        using var db = YeniVeritabani();
        var yukleyici = new GuvenliResimYukleyici(db, new SahteOrtam());

        var (basarili, _, hata) = await yukleyici.YukleAsync(Dosya("logo.png", Array.Empty<byte>()), KafeId);

        Assert.False(basarili);
        Assert.Equal("Dosya seçilmedi.", hata);
    }

    [Fact]
    public async Task Iki_megabayttan_buyuk_dosya_reddedilir()
    {
        using var db = YeniVeritabani();
        var yukleyici = new GuvenliResimYukleyici(db, new SahteOrtam());
        var buyuk = new byte[GuvenliResimYukleyici.MaksimumBoyutBayt + 1];
        Png.CopyTo(buyuk, 0);

        var (basarili, _, hata) = await yukleyici.YukleAsync(Dosya("logo.png", buyuk), KafeId);

        Assert.False(basarili);
        Assert.Contains("en fazla 2 MB", hata);
        Assert.Empty(db.Gorseller);
    }

    [Fact]
    public async Task Imzayi_tasiyamayacak_kadar_kisa_dosya_reddedilir()
    {
        using var db = YeniVeritabani();
        var yukleyici = new GuvenliResimYukleyici(db, new SahteOrtam());

        var (basarili, _, _) = await yukleyici.YukleAsync(Dosya("logo.jpg", new byte[] { 0xFF, 0xD8, 0xFF }), KafeId);

        Assert.False(basarili);
        Assert.Empty(db.Gorseller);
    }

    [Fact]
    public async Task Kafe_gorsel_sayisi_sinirina_ulasinca_yeni_gorsel_reddedilir()
    {
        using var db = YeniVeritabani();
        for (var i = 0; i < GuvenliResimYukleyici.KafeBasinaMaksimumGorsel; i++)
        {
            db.Gorseller.Add(KayitliGorsel(KafeId));
        }
        await db.SaveChangesAsync();
        var yukleyici = new GuvenliResimYukleyici(db, new SahteOrtam());

        var (basarili, _, hata) = await yukleyici.YukleAsync(Dosya("logo.png", Png), KafeId);

        Assert.False(basarili);
        Assert.Contains($"En fazla {GuvenliResimYukleyici.KafeBasinaMaksimumGorsel} görsel", hata);

        // Sınır kafe başına: başka bir kafe yükleyebilir.
        Assert.True((await yukleyici.YukleAsync(Dosya("logo.png", Png), KafeId + 1)).Basarili);
    }

    [Fact]
    public async Task Sinirdayken_mevcut_gorseli_degistirmeye_izin_verilir()
    {
        using var db = YeniVeritabani();
        var eskiLogo = KayitliGorsel(KafeId);
        db.Gorseller.Add(eskiLogo);
        for (var i = 1; i < GuvenliResimYukleyici.KafeBasinaMaksimumGorsel; i++)
        {
            db.Gorseller.Add(KayitliGorsel(KafeId));
        }
        await db.SaveChangesAsync();
        var yukleyici = new GuvenliResimYukleyici(db, new SahteOrtam());

        // Yeni logo kaydedilince eskisi silinecek; o yüzden eski logo kotada sayılmaz.
        var (basarili, _, hata) = await yukleyici.YukleAsync(Dosya("logo.png", Png), KafeId, $"/gorsel/{eskiLogo.Id}");

        Assert.True(basarili, hata);
    }

    [Fact]
    public async Task Kafenin_depolama_alani_dolunca_yeni_gorsel_reddedilir()
    {
        using var db = YeniVeritabani();
        db.Gorseller.Add(KayitliGorsel(KafeId, GuvenliResimYukleyici.KafeBasinaMaksimumBayt - 5));
        await db.SaveChangesAsync();
        var yukleyici = new GuvenliResimYukleyici(db, new SahteOrtam());

        var (basarili, _, hata) = await yukleyici.YukleAsync(Dosya("logo.png", Png), KafeId);

        Assert.False(basarili);
        Assert.Contains("MB alan doldu", hata);
        Assert.Single(db.Gorseller);
    }

    [Fact]
    public async Task Sistem_genelindeki_sinir_dolunca_hicbir_kafe_yukleyemez()
    {
        using var db = YeniVeritabani();
        // Toplam alan başka kafelerin görselleriyle (her biri kendi kotasının altında) dolmuş.
        var kafeBasina = GuvenliResimYukleyici.KafeBasinaMaksimumBayt;
        for (var i = 0; i < GuvenliResimYukleyici.ToplamMaksimumBayt / kafeBasina; i++)
        {
            db.Gorseller.Add(KayitliGorsel(100 + i, kafeBasina));
        }
        await db.SaveChangesAsync();
        var yukleyici = new GuvenliResimYukleyici(db, new SahteOrtam());

        var (basarili, _, hata) = await yukleyici.YukleAsync(Dosya("logo.png", Png), KafeId);

        Assert.False(basarili);
        Assert.Contains("geçici olarak kapalı", hata);
    }

    [Fact]
    public async Task Silme_veritabanindaki_gorseli_kaldirir()
    {
        using var db = YeniVeritabani();
        var silinecek = KayitliGorsel(KafeId);
        var kalacak = KayitliGorsel(KafeId);
        db.Gorseller.AddRange(silinecek, kalacak);
        await db.SaveChangesAsync();
        var yukleyici = new GuvenliResimYukleyici(db, new SahteOrtam());

        await yukleyici.SilAsync($"/gorsel/{silinecek.Id}");

        Assert.Equal(kalacak.Id, Assert.Single(db.Gorseller).Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/gorsel/guid-degil")]
    public async Task Gecersiz_yolla_silme_hicbir_seye_dokunmaz(string? yol)
    {
        using var db = YeniVeritabani();
        db.Gorseller.Add(KayitliGorsel(KafeId));
        await db.SaveChangesAsync();
        var yukleyici = new GuvenliResimYukleyici(db, new SahteOrtam());

        await yukleyici.SilAsync(yol);

        Assert.Single(db.Gorseller);
    }

    [Fact]
    public async Task Eski_surumden_kalan_disk_gorseli_silinir()
    {
        var kok = Directory.CreateTempSubdirectory("smartmenu-test-");
        try
        {
            var wwwroot = Directory.CreateDirectory(Path.Combine(kok.FullName, "wwwroot"));
            var eskiGorsel = Path.Combine(Directory.CreateDirectory(Path.Combine(wwwroot.FullName, "img")).FullName, "eski.png");
            File.WriteAllBytes(eskiGorsel, Png);
            using var db = YeniVeritabani();
            var yukleyici = new GuvenliResimYukleyici(db, new SahteOrtam { WebRootPath = wwwroot.FullName });

            await yukleyici.SilAsync("/img/eski.png");

            Assert.False(File.Exists(eskiGorsel));
        }
        finally
        {
            kok.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("../gizli.json")]
    [InlineData("/img/../../gizli.json")]
    [InlineData("/../wwwroot-kopya/gizli.json")]
    public async Task Wwwroot_disindaki_dosya_sildirilemez(string yol)
    {
        var kok = Directory.CreateTempSubdirectory("smartmenu-test-");
        try
        {
            var wwwroot = Directory.CreateDirectory(Path.Combine(kok.FullName, "wwwroot"));
            // "wwwroot-kopya" adı "wwwroot" ile başlıyor: kök kontrolü sadece ön eke bakıyor olsaydı bu klasör de silinebilirdi.
            Directory.CreateDirectory(Path.Combine(kok.FullName, "wwwroot-kopya"));
            var hedefler = new[]
            {
                Path.Combine(kok.FullName, "gizli.json"),
                Path.Combine(kok.FullName, "wwwroot-kopya", "gizli.json")
            };
            foreach (var hedef in hedefler)
            {
                File.WriteAllText(hedef, "{}");
            }
            using var db = YeniVeritabani();
            var yukleyici = new GuvenliResimYukleyici(db, new SahteOrtam { WebRootPath = wwwroot.FullName });

            await yukleyici.SilAsync(yol);

            Assert.All(hedefler, hedef => Assert.True(File.Exists(hedef)));
        }
        finally
        {
            kok.Delete(recursive: true);
        }
    }
}
