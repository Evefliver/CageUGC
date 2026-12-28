using System.IO;
using System.Text.Json;
using CageUGC;

internal static partial class GameReplay
{
    internal static void GiaCheck(string root)
    {
        var folder=Path.Combine(root,"..","classic-editor-study","evidence","sandbox-20261205");
        var records=new List<object>();
        int failed=0;
        foreach(var (planFile,reference,exported) in new[]{
            ("timing-wire-plan.json","classic-ui-wiring-timing-draft.gia","classic-ui-timing-readback.gia"),
            ("complex-wire-reflow-approved-plan.json","classic-complex-reflow-wiring-draft.gia","classic-reflow-native-readback.gia")})
        {
            var plan=GraphPlan.Parse(File.ReadAllBytes(Path.Combine(folder,planFile)));
            var original=new GiaGraph(File.ReadAllBytes(Path.Combine(folder,reference)));
            var actual=new GiaGraph(File.ReadAllBytes(Path.Combine(folder,exported)));
            var before=GraphReadback.Compare(plan,original,original);
            var after=GraphReadback.Compare(plan,original,actual);
            var patch=GraphReadback.Patch(plan,original);
            var generated=new GiaGraph(patch.Bytes);
            var compare=GraphReadback.Compare(plan,generated,actual);
            var repeated=GraphReadback.Patch(plan,generated);
            bool passed=after.Passed && !before.Passed && before.Missing.Length==plan.Wires.Length &&
                compare.Passed && patch.Added==plan.Wires.Length && repeated.Added==0 && repeated.Bytes.SequenceEqual(patch.Bytes);
            if(!passed)failed++;
            records.Add(new {file=planFile,reference,exported,plan.Sha256,expected=plan.Wires.Length,passed,
                original=original.Summary(),actual=actual.Summary(),before,after,compare,patch.Added,generated=generated.Summary(),
                idempotent=repeated.Added==0});
        }
        var limit=new GiaGraph(File.ReadAllBytes(Path.Combine(folder,"farm-plot-native-overlimit.gia")));
        if(limit.Mode!="overlimit")failed++;
        Console.WriteLine(JsonSerializer.Serialize(new{preset="gia",count=records.Count,failed,records,overlimit=limit.Summary()},Store.Wire));
        if(failed!=0)Environment.ExitCode=2;
    }
}
