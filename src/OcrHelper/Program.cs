using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace CageUGC.Ocr
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            if (args.Length is < 1 or > 2) return 2;
            try
            {
                var language = args.Length == 2 ? args[1] : null;
                var engine = string.IsNullOrWhiteSpace(language) ? OcrEngine.TryCreateFromUserProfileLanguages() :
                    OcrEngine.TryCreateFromLanguage(new Language(language));
                if (engine == null)
                    throw new InvalidOperationException("No installed Windows OCR language was available for the selected language.");

                if (args[0] == "--stdio")
                {
                    // Each request is one Base64 JPEG, each response a single JSON line.
                    string line;
                    while ((line = Console.ReadLine()) != null)
                    {
                        using (var image = new MemoryStream(Convert.FromBase64String(line), false))
                            Console.WriteLine(Recognize(image, engine).GetAwaiter().GetResult());
                    }
                }
                else
                {
                    using (var image = File.OpenRead(args[0]))
                        Console.WriteLine(Recognize(image, engine).GetAwaiter().GetResult());
                }
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.Message);
                return 1;
            }
        }

        private static async Task<string> Recognize(Stream input, OcrEngine engine)
        {
            using (var stream = input.AsRandomAccessStream())
            {
                var decoder = await BitmapDecoder.CreateAsync(stream);
                using (var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore))
                {
                    var result = await engine.RecognizeAsync(bitmap);
                    var words = new List<object>();
                    int lineIndex = 0;
                    foreach (var line in result.Lines)
                    {
                        foreach (var word in line.Words)
                        {
                            var rect = word.BoundingRect;
                            words.Add(new { text = word.Text, line = lineIndex, x = rect.X, y = rect.Y, width = rect.Width, height = rect.Height });
                        }
                        lineIndex++;
                    }
                    return new JavaScriptSerializer().Serialize(new { language = engine.RecognizerLanguage.LanguageTag, text = result.Text, words });
                }
            }
        }
    }
}
