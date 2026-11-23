using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SmartMenu.Data;
using SmartMenu.Models;
using SmartMenu.Services;

namespace SmartMenu.Tests;

// E-posta doğrulama ve şifre sıfırlama bağlantıları (bkz. Services/HesapTokenServisi.cs).
// Servis toplu silme/güncelleme (ExecuteDelete/ExecuteUpdate) kullandığı için EF'nin bellek içi sağlayıcısı yetmez;
// bellekte çalışan bir SQLite veritabanı kullanılır. Her test kendi boş veritabanıyla başlar.
public sealed class HesapTokenServisiTestleri : IDisposable
{
    private const int KafeId = 1;
    private const int DigerKafeId = 2;

    private readonly SqliteConnection _baglanti;

    public HesapTokenServisiTestleri()
    {
        // Bellek içi SQLite veritabanı bağlantı açık kaldıkça yaşar.
        _baglanti = new SqliteConnection("DataSource=:memory:");
        _baglanti.Open();

        using var db = YeniBaglam();
        db.Database.EnsureCreated();
        db.Kafeler.AddRange(Kafe(KafeId), Kafe(DigerKafeId));
        db.SaveChanges();
    }

    public void Dispose() => _baglanti.Dispose();

    // Toplu güncellemeler takip edilen nesnelere yansımaz; kontrolleri her seferinde yeni bir bağlamla yapıyoruz.
    private ApplicationDbContext YeniBaglam() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(_baglanti).Options);

    private static Cafe Kafe(int id) => new()
    {
        Id = id,
        Ad = $"Kafe {id}",
        Email = $"kafe{id}@ornek.test",
        SifreHash = "test",
        GuvenlikDamgasi = "damga"
    };

    private static string Ozet(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private async Task<string?> UretAsync(int cafeId = KafeId, EpostaTokenAmaci amac = EpostaTokenAmaci.EpostaDogrulama)
    {
        using var db = YeniBaglam();
        return await new HesapTokenServisi(db).UretAsync(cafeId, amac);
    }

    [Fact]
    public async Task Uretilen_token_adreste_kullanilabilir_ve_256_bit()
    {
        var token = await UretAsync();

        Assert.NotNull(token);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", token);
    }

    [Fact]
    public async Task Veritabaninda_tokenin_kendisi_degil_ozeti_saklanir()
    {
        var token = await UretAsync();

        using var db = YeniBaglam();
        var kayit = Assert.Single(db.EpostaTokenlari);
        Assert.NotEqual(token, kayit.TokenHash);
        Assert.Equal(Ozet(token!), kayit.TokenHash);
        Assert.Equal(KafeId, kayit.CafeId);
        Assert.Null(kayit.KullanilmaTarihi);
    }

    [Theory]
    [InlineData(EpostaTokenAmaci.EpostaDogrulama, 24)]
    [InlineData(EpostaTokenAmaci.SifreSifirlama, 1)]
    public async Task Gecerlilik_suresi_amaca_gore_belirlenir(EpostaTokenAmaci amac, int beklenenSaat)
    {
        await UretAsync(amac: amac);

        using var db = YeniBaglam();
        var kayit = Assert.Single(db.EpostaTokenlari);
        Assert.Equal(TimeSpan.FromHours(beklenenSaat), kayit.SonKullanmaTarihi - kayit.OlusturulmaTarihi);
    }

    // Kayıtları geçmişe taşır: bekleme süresini ya da geçerlilik süresini beklemeden denemek için.
    private async Task GecmiseTasiAsync(TimeSpan sure)
    {
        using var db = YeniBaglam();
        foreach (var kayit in await db.EpostaTokenlari.ToListAsync())
        {
            kayit.OlusturulmaTarihi -= sure;
            kayit.SonKullanmaTarihi -= sure;
        }
        await db.SaveChangesAsync();
    }

    private async Task<Cafe?> GecerliKafeAsync(string? token, EpostaTokenAmaci amac = EpostaTokenAmaci.EpostaDogrulama)
    {
        using var db = YeniBaglam();
        return await new HesapTokenServisi(db).GecerliTokeninKafesiAsync(token, amac);
    }

    [Fact]
    public async Task Gecerli_token_sahibi_olan_kafeyi_bulur()
    {
        var token = await UretAsync();

        var kafe = await GecerliKafeAsync(token);

        Assert.Equal(KafeId, kafe?.Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("uydurma-token")]
    public async Task Bos_ya_da_uydurma_token_reddedilir(string? token)
    {
        await UretAsync();

        Assert.Null(await GecerliKafeAsync(token));
    }

    [Fact]
    public async Task Dogrulama_tokeni_sifre_sifirlamada_kullanilamaz()
    {
        var token = await UretAsync(amac: EpostaTokenAmaci.EpostaDogrulama);

        Assert.Null(await GecerliKafeAsync(token, EpostaTokenAmaci.SifreSifirlama));
    }

    [Fact]
    public async Task Token_bir_kez_kullanilabilir()
    {
        var token = await UretAsync();

        using (var db = YeniBaglam())
        {
            var kafe = await new HesapTokenServisi(db).KullanAsync(token, EpostaTokenAmaci.EpostaDogrulama);
            Assert.Equal(KafeId, kafe?.Id);
            // KullanAsync kaydetmez; çağıran taraf (ör. şifre değişikliğiyle birlikte) kaydeder.
            await db.SaveChangesAsync();
        }

        Assert.Null(await GecerliKafeAsync(token));
    }

    [Fact]
    public async Task Suresi_dolan_token_reddedilir()
    {
        var token = await UretAsync(amac: EpostaTokenAmaci.SifreSifirlama);

        await GecmiseTasiAsync(TimeSpan.FromHours(1) + TimeSpan.FromMinutes(1));

        Assert.Null(await GecerliKafeAsync(token, EpostaTokenAmaci.SifreSifirlama));
    }

    [Fact]
    public async Task Yeni_baglanti_gonderilince_eskisi_gecersiz_olur()
    {
        var eskiToken = await UretAsync();
        await GecmiseTasiAsync(TimeSpan.FromMinutes(2));

        var yeniToken = await UretAsync();

        Assert.NotNull(yeniToken);
        Assert.Null(await GecerliKafeAsync(eskiToken));
        Assert.Equal(KafeId, (await GecerliKafeAsync(yeniToken))?.Id);
    }
}
