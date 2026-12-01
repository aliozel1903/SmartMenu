// E-posta adresleri sayfa kaynağında ters yazılı durur (data-adres="ved.elpmek@olleh") ve "mailto:" hiç geçmez;
// sayfayı tarayıp e-posta toplayan botların aradığı biçime uymaz. Gerçek adres sadece tıklanınca birleştirilir
// ve doğrudan e-posta uygulamasına verilir; sayfada hiçbir zaman yazılı görünmez.
// Kullanım: <button type="button" class="eposta-gizli" data-adres="...ters adres...">İletişim</button>
document.querySelectorAll('.eposta-gizli').forEach(function (dugme) {
    dugme.addEventListener('click', function () {
        var adres = dugme.dataset.adres.split('').reverse().join('');
        window.location.href = ['mail', 'to:'].join('') + adres;
    });
});
