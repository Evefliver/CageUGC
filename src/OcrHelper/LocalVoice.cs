using System;
using System.Linq;
using System.Speech.Recognition;
using System.Text;

// Short, user-initiated, offline grammar. The parent receives text only and
// never executes a recognition result without a separate action.
internal static class LocalVoice
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding=new UTF8Encoding(false);
        if(args.Length<2||(args[0]!="--listen"&&args[0]!="--check"))return 2;
        try
        {
            var engine=SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(r=>r.Culture.Name=="zh-CN");
            if(engine==null){Console.WriteLine("no-language");return 0;}
            using(var recognizer=new SpeechRecognitionEngine(engine))
            {
                var commands=new Choices(args.Skip(1).ToArray());
                var grammar=new GrammarBuilder {Culture=engine.Culture};
                grammar.Append(commands);
                var next=new GrammarBuilder {Culture=engine.Culture};
                next.Append("然后");next.Append(commands);
                grammar.Append(next,0,2);
                recognizer.LoadGrammar(new Grammar(grammar));
                if(args[0]=="--check"){Console.WriteLine(engine.Culture.Name);return 0;}
                recognizer.SetInputToDefaultAudioDevice();
                recognizer.InitialSilenceTimeout=TimeSpan.FromSeconds(4);
                recognizer.BabbleTimeout=TimeSpan.FromSeconds(4);
                var result=recognizer.Recognize(TimeSpan.FromSeconds(6));
                Console.WriteLine(result==null||result.Confidence<0.54f?"no-match":result.Text);
                return 0;
            }
        }
        catch{Console.WriteLine("unavailable");return 0;}
    }
}
