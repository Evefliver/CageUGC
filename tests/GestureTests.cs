using CageUGC;
using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using Keys = System.Windows.Forms.Keys;

internal static class GestureTests
{
    internal static async Task Run(Action<bool,string> check, Action<Action,string,string> reject)
    {
        static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, Store.Wire);
        static InputGesture Plan(string action, object value) => InputGesture.Parse(action, Json(value));
        foreach (string name in new[] { "cage_key_hold", "cage_mouse_hold", "cage_drag", "cage_long_drag", "cage_input_combo" })
        {
            check(AutomationJournal.PreviewWorthy(name, default), name + " follows desktop preview rules");
            reject(() => Mcp.CallCore(Json(new { name }), new Settings(), false, null, default).GetAwaiter().GetResult(),
                "CG309", name + " requires permission before any input");
        }
        var rect = new Rectangle(-100, 15, 200, 80);
        var args = Json(new { action = "longdrag", point = new[] { 0, 0 }, toPoint = new[] { 1, 1 } });
        var relative = InputGesture.Parse("longdrag", args, rect);
        check(relative.Start == new Point(-100, 15) && relative.End == new Point(99, 94) &&
            relative.HoldMs == 600 && relative.DurationMs == 350, "relative long drag maps both corners and default times");
        Flows.ValidateSteps(Json(new[] { args }), true);
        reject(() => Flows.ValidateSteps(Json(new[] { args }), false), "CG309", "flow drag requires input permission");
        reject(() => Flows.ValidateSteps(Json(new object[] { new { action = "key", value = "A" },
            new { action = "drag", point = new[] { 0, 0 }, toPoint = new object[] { "1", 0 } } }), true),
            "CG304", "flow preflights malformed endpoint before step one");
        reject(() => Plan("drag", new { x = 1, y = 1, toX = 2 }), "CG304", "missing endpoint refused");
        reject(() => Plan("drag", new { x = 1, y = 1, toX = 2, toY = 2, holdMs = 9800, durationMs = 201 }), "CG304", "overall duration cap");
        reject(() => Plan("longpress", new { x = 1, y = 1, button = "invalid" }), "CG304", "unknown button refused");
        reject(() => Plan("keyhold", new { value = "A", durationMs = 1.5 }), "CG304", "fractional duration refused");
        reject(() => Plan("keyhold", new { value = "Ctrl+Ctrl+S" }), "CG304", "duplicate modifier refused");
        reject(() => Plan("longdrag", new { x = 0, y = 0, toX = 1, toY = 1, holdMs = 0 }), "CG304", "long drag requires a hold");

        List<(Keys Key, bool Down)> events = [];
        List<Point> moves = [];
        void Send(Keys key, bool down) => events.Add((key, down));
        var drag = Plan("longdrag", new { x = 3, y = 6, toX = 80, toY = 42, holdMs = 42, durationMs = 70,
            releaseDelayMs = 17, button = "right", modifiers = "Ctrl+Shift" });
        var timer = Stopwatch.StartNew();
        long firstMove = -1, lastMove = -1;
        await drag.Run("test", _ => { }, p =>
        {
            if (moves.Count == 1) firstMove = timer.ElapsedMilliseconds;
            lastMove = timer.ElapsedMilliseconds;
            moves.Add(p);
        }, Send, default);
        check(moves[0] == drag.Start && moves[^1] == drag.End && firstMove >= 42 && lastMove >= 112 &&
            timer.ElapsedMilliseconds >= 129, "long drag holds before moving and settles on exact target");
        check(events.SequenceEqual([(Keys.ControlKey,true), (Keys.ShiftKey,true), (Keys.RButton,true),
            (Keys.RButton,false), (Keys.ShiftKey,false), (Keys.ControlKey,false)]), "mouse releases before modifiers in reverse order");

        events.Clear();
        await Plan("doubleclick", new { x = 0, y = 0 }).Run("test", _ => { }, _ => { }, Send, default);
        check(events.SequenceEqual([(Keys.LButton,true), (Keys.LButton,false), (Keys.LButton,true), (Keys.LButton,false)]),
            "double click sends two complete pairs");
        events.Clear();
        using var cancel = new CancellationTokenSource();
        try
        {
            await Plan("keyhold", new { value = "Shift+W" }).Run("test", _ => { }, _ => { },
                (k,d) => { Send(k,d); if (k == Keys.W && d) cancel.Cancel(); }, cancel.Token);
            throw new Exception("expected cancellation");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        check(events.SequenceEqual([(Keys.ShiftKey,true), (Keys.W,true), (Keys.W,false), (Keys.ShiftKey,false)]),
            "cancelled key hold releases whole chord");
        events.Clear();
        reject(() => drag.Run("test", _ => { }, _ => { }, (k,d) =>
        {
            if (k == Keys.ShiftKey) throw new CageException("CG306", "test");
            Send(k,d);
        }, default).GetAwaiter().GetResult(), "CG306", "partial down failure propagated");
        check(events.SequenceEqual([(Keys.ControlKey,true),(Keys.ControlKey,false)]), "only accepted downs are released");
        events.Clear();
        var motion = Plan("drag", new { x = 1, y = 1, toX = 40, toY = 90, button = "middle", durationMs = 32 });
        reject(() => motion.Run("test", p =>
        {
            if (events.Count > 0) throw new CageException("CG302", "focus changed");
        }, _ => { }, Send, default).GetAwaiter().GetResult(), "CG302", "focus loss during drag interrupts motion");
        check(events.SequenceEqual([(Keys.MButton,true),(Keys.MButton,false)]), "interrupted drag releases middle button");
        events.Clear();
        reject(() => motion.Run("test", p =>
        {
            if (p == motion.End) throw new CageException("CG303", "occluded");
        }, _ => { }, Send, default).GetAwaiter().GetResult(), "CG303", "endpoint checked before mouse down");
        check(events.Count == 0, "occluded endpoint sends nothing");
        check(KeyboardKeys.Parse("W+A+Space").SequenceEqual([Keys.W, Keys.A, Keys.Space]), "ordinary multi-key chord");
        check(KeyboardKeys.Parse("RCtrl+LShift+RAlt+Q").SequenceEqual([Keys.RControlKey, Keys.LShiftKey, Keys.RMenu, Keys.Q]),
            "left and right modifiers retain identity");
        check(KeyboardKeys.Parse("LCtrl+RCtrl").Length == 2, "distinct sides allowed");
        check(KeyboardKeys.Parse("1+NumPad1+NumPadEnter+NumAdd").SequenceEqual([Keys.D1, Keys.NumPad1, KeyboardKeys.PadEnter, Keys.Add]),
            "keypad keys independent of digit row");
        check(KeyboardKeys.VirtualKey(KeyboardKeys.PadEnter) == (int)Keys.Enter && KeyboardKeys.Extended(KeyboardKeys.PadEnter) == 1 &&
            KeyboardKeys.Extended(Keys.Enter) == 0 && KeyboardKeys.Extended(Keys.RControlKey) == 1 &&
            KeyboardKeys.Extended(Keys.RMenu) == 1 && KeyboardKeys.Extended(Keys.RShiftKey) == 0, "extended keyboard flags");
        check(KeyboardKeys.Parse("-+=+[+]+;+/").Length == 6, "physical punctuation");
        check(KeyboardKeys.Parse("Ctrl++").SequenceEqual([Keys.ControlKey, Keys.Oemplus]), "plus key alias");
        check(KeyboardKeys.Parse("Win+CapsLock+ScrollLock+NumLock+PrtSc+Pause").Length == 6, "system key names");
        reject(() => KeyboardKeys.Parse("Shift+LShift"), "CG304", "ambiguous modifier family");
        reject(() => KeyboardKeys.Parse("W+w"), "CG304", "duplicate ordinary key");
        reject(() => KeyboardKeys.Parse("W+0x41"), "CG304", "no arbitrary virtual key codes");
        reject(() => KeyboardKeys.Parse("A+B+C+D+E+F+G+H+I+J+K+L+M"), "CG304", "bounded chord size");
        reject(() => Plan("combo", new { value="W+A",tap="A" }), "CG304", "tap cannot release a held key");
        reject(() => Plan("combo", new { value="W",durationMs=80,tap="Space",tapDelayMs=40,tapDurationMs=50 }), "CG304", "tap within deadline");
        reject(() => Plan("combo", new { value="W",x=2,y=3,dx=1 }), "CG304", "no mixed absolute and relative motion");
        reject(() => Plan("combo", new { value="W",button="left" }), "CG304", "no untargeted click");
        reject(() => Plan("longpress", new { x=1,y=2,modifiers="W" }), "CG304", "ordinary keys use keys field");
        check(Plan("drag", new { x=1,y=2,toX=5,toY=6, keys="W+D", modifiers="RShift" })
            .KeysToHold.SequenceEqual([Keys.RShiftKey, Keys.W, Keys.D]), "keyboard-supported drag");
        var combo = Plan("combo", new { value="W+D", x=1, y=1, toX=50, toY=20, durationMs=120,
            tap="Space",tapDelayMs=10,tapDurationMs=70,button="left",mouseDelayMs=30,mouseDurationMs=70 });
        moves.Clear();
        await combo.Run("test", _=>{},moves.Add, Send,default);
        check(moves[0]==combo.Start && moves[^1]==combo.End, "combo motion reaches target");
        check(events.SequenceEqual([(Keys.W,true),(Keys.D,true),(Keys.Space,true),(Keys.LButton,true),
            (Keys.Space,false),(Keys.LButton,false),(Keys.D,false),(Keys.W,false)]), "overlapping tap and click release independently");
        moves.Clear();
        var look = Plan("combo", new { value="W+A",dx=-37,dy=19,durationMs=95 });
        await look.Run("test",_=>{},_=>throw new Exception("absolute motion"),Send,default,moves.Add);
        check(moves.Sum(p=>p.X)==-37 && moves.Sum(p=>p.Y)==19, "relative movement preserves signed total");
        events.Clear();
        using var interrupt = new CancellationTokenSource();
        try
        {
            await combo.Run("test", _=>{}, _=>{}, (k,d)=>{ Send(k,d); if (k==Keys.LButton && d) interrupt.Cancel(); }, interrupt.Token);
            throw new Exception("expected interruption");
        }
        catch (OperationCanceledException) when (interrupt.IsCancellationRequested) { }
        check(events.SequenceEqual([(Keys.W,true),(Keys.D,true),(Keys.Space,true),(Keys.LButton,true),
            (Keys.LButton,false),(Keys.Space,false),(Keys.D,false),(Keys.W,false)]), "combo cancellation releases mouse and all held keys");
    }
}
