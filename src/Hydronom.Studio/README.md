# Hydronom Studio

Cross-platform desktop operations observation, .NET 8 / Avalonia 11.3.9. First increment: actual read-only Gateway status.

Start Gateway locally, then Studio:

```sh
dotnet run --project src/HydronomOps.Gateway -- --urls http://127.0.0.1:5186
dotnet run --project src/Hydronom.Studio
```

Monitor the local Gateway. The default address is a local origin, not an assumed running service. All displayed data comes from the versioned status endpoint. The last reported sensor health is not a physical safety assertion. Gateway failure clears values. Five-second freshness is display policy; no actuation or command authority is present. Linux requires a supported graphical desktop (X11/XWayland). The current Gateway has no authentication boundary; only loopback origins are accepted. Do not expose its ports to an untrusted network.

Windows ve Linux masaüstünde aynı kod tabanı. Gateway'i yerelde başlat, Studio'yu aç ve Monitor düğmesine bas. Veri gelmiyorsa değer uydurulmaz; bağlantı hatasında eski değerler temizlenir. Mevcut aşamada komut gönderme ve fiziksel kontrol yoktur. Gerçek kart veya grafik oturumu kabul testi ayrıca gereklidir.

Avalonia platform support: https://docs.avaloniaui.net/docs/supported-platforms
