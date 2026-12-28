using System.Drawing;
using System.Text.Json;
using CageUGC;
using Keys = System.Windows.Forms.Keys;

internal static partial class StudioTests
{
    private static JsonElement J(object value) => JsonSerializer.SerializeToElement(value);
    internal static async Task Run(Action<bool,string> check, Action<Action,string,string> reject)
    {
        Dispatch(check,reject);
        await Perception(check,reject);
        await Resolution(check,reject);
        VisualText.Row[] objectives=[new("收集钥匙（2 / 4）",0,0,0,0){Confidence=.98}];
        check(TextCondition.Find(objectives,J(new {textMatch="counter",atLeast=2,total=4}),"收集钥匙") is {Current:2,Total:4},"read normalized objective counter");
        check(TextCondition.Find(objectives,J(new {textMatch="counter",atLeast=3}),"收集钥匙")==null,"counter threshold guards trigger");
        check(TextCondition.Find(objectives,J(new {textMatch="contains"}),"钥匙")!=null &&
            TextCondition.Find(objectives,J(new {}),"钥匙")==null,"only explicit substring match");
        reject(()=>TextCondition.Validate(J(new {textMatch="counter",atLeast=5,total=4})),"CG351","invalid counter thresholds");
        check(QxCommand.PartySlots(J(new{partySlots=new[]{1,20,19,7}})).Length==4,"explicit parties");
        reject(()=>QxCommand.PartySlots(J(new{partySlots=new[]{1,1}})),"CG355","reject duplicate team slot");
        reject(()=>QxCommand.PartySlots(J(new{partySlots=new[]{31}})),"CG355","reject offscreen team slot");
        reject(()=>QxCommand.Transition(QxScene.Bake,"playtest",false),"CG355","refuse uploads without approval");
        check(QxCommand.Transition(QxScene.Options,"playtest",true).Wait.Contains(QxScene.EmptyTeam) &&
            QxCommand.Transition(QxScene.EmptyTeam,"playtest",true).Target=="快速编队" &&
            QxCommand.Transition(QxScene.ReadyTeam,"playtest",true).Target=="开始挑战","trial party handoff");
        string stream = Guid.NewGuid().ToString("N"), instance = Guid.NewGuid().ToString("N");
        var step = J(new { action = "keyhold", value = "W", durationMs = 2400 });
        var args = J(new { steps = new[] { step } });
        check(LiveDrive.Editable(args) && !LiveDrive.Editable(J(new { steps = new[] { step, step } })) &&
            !LiveDrive.Editable(J(new { steps = new[] { new { action = "combo", value = "A", point = new[] { .1, .2 } } } })),
            "one live relative gesture can be edited");
        var state = new LiveDrive.State([Keys.W], 360, 0, []);
        state = state.Edit(J(new { action = "addKeys", value = "D", revision = 0 }), 100, out _, out _);
        check(state.Held.SequenceEqual(new[] { Keys.W, Keys.D }), "diagonal movement keeps W");
        state = state.Edit(J(new { action = "update", releaseKeys = "D", addKeys = "A", tap = "Space", dx = 13,
            dy = -7, moveMs = 90, durationMs = 1000 }), 110, out var camera, out int move);
        check(state.Held.SequenceEqual(new[] { Keys.W, Keys.A }) && camera == new Point(13,-7) &&
            state.Until == 1110 && state.Pulses.Length == 1 && move == 90, "atomic movement, jump and turn");
        reject(() => state.Edit(J(new { action = "extend", durationMs = 8891 }), 111, out _, out _), "CG304", "extensions cannot bypass hold cap");
        reject(() => state.Edit(J(new { action = "replace", value = "Space" }), 112, out _, out _), "CG304", "live tap conflict");
        reject(() => state.Edit(J(new { action = "steer", dx = 4097 }), 115, out _, out _), "CG304", "relative bound");
        reject(() => state.Edit(J(new { action = "releaseKeys", value = "D" }), 120, out _, out _), "CG304", "cannot release foreign key");
        reject(() => state.Edit(J(new { action = "update", revision = 1, value = "S" }), 333, out _, out _), "CG333", "stale update rejected");
        reject(() => state.Edit(J(new { action = "extend", durationMs = 100 }), 1110, out _, out _), "CG333", "cannot revive expired hold");
        state = state.Edit(J(new { action = "extend", durationMs = 8890 }), 240, out _, out _);
        check(state.Until == 10000 && state.Pulses.Length == 0, "extend bounded and tap expired");

        using (var drive = LiveDrive.Open(stream, instance, 12, args))
        using (var cancel = new CancellationTokenSource(1800))
        {
            var events = new List<string>();
            var delta = Point.Empty;
            LiveDrive.Current.Value = drive;
            try
            {
                var task = InputGesture.Parse("keyhold", step).Run("A", _ => { }, _ => { },
                    (k,d) => events.Add((d ? "+" : "-") + k), cancel.Token, d => delta.Offset(d.X, d.Y));
                var edit = J(new { action = "addKeys", value = "D", stream });
                foreach (var (who,pid) in new[] { ("B",12), (instance,13) })
                {
                    try { await LiveDrive.Send(edit, who, pid, cancel.Token); check(false, "allow invalid live owner"); }
                    catch (CageException e) { check(e.Code == "CG333", "live update requires caller ID " + pid); }
                }
                await LiveDrive.Send(edit, instance, 12, cancel.Token);
                await LiveDrive.Send(J(new { action = "update", stream, addKeys = "A", releaseKeys = "D", tap = "Space",
                    tapDurationMs = 42, dx = -19, moveMs = 43 }), instance, 12, cancel.Token);
                await Task.Delay(110);
                await LiveDrive.Send(J(new { action = "replace", stream, value = "W+S" }), instance, 12, cancel.Token);
                cancel.Cancel();
                try { await task; } catch (OperationCanceledException) { }
                check(string.Join(",", events) == "+W,+D,-D,+A,+Space,-Space,-A,+S,-S,-W" &&
                    delta == new Point(-19,0), "live changes preserve shared key and cancel releases all input");
            }
            finally { LiveDrive.Current.Value = null; }
        }
    }
}
