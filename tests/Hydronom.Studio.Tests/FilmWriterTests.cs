using Hydronom.Studio.Client.Fleet;
using Xunit;

namespace Hydronom.Studio.Tests;

public sealed class FilmWriterTests
{
    [Fact]
    public void AFilmGetsItsNameOnlyWhenItIsComplete()
    {
        if (!FilmWriter.IsAvailable) return; // The encoder belongs to Windows; Studio offers films only there.
        string folder = Path.Combine(Path.GetTempPath(), "hyd-film-" + Guid.NewGuid().ToString("N")), file = Path.Combine(folder, "a.mp4"), broken = Path.Combine(folder, "b.mp4");
        var picture = new byte[320 * 180 * 4];
        try
        {
            using (var film = new FilmWriter(file, 320, 180, 20))
            {
                for (int i = 0; i < 30; i++)
                {
                    picture.AsSpan().Fill((byte)(i * 8));
                    film.Add(picture);
                }
                Assert.False(File.Exists(file));
                film.Finish();
                Assert.Equal(30, film.Frames);
            }
            var bytes = File.ReadAllBytes(file);
            Assert.Equal("ftyp"u8.ToArray(), bytes[4..8]);
            Assert.True(bytes.AsSpan().IndexOf("avc1"u8) > 0);
            using (var film = new FilmWriter(broken, 320, 180, 20)) film.Add(picture);
            Assert.Equal([file], Directory.GetFiles(folder));
            Assert.Throws<IOException>(() => new FilmWriter(file, 320, 180, 20));
            Assert.Throws<ArgumentException>(() => new FilmWriter(broken, 321, 180, 20));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
