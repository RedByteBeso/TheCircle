using System.Text;
using System.Text.Json;
using Microsoft.Maui.Controls.Shapes;
namespace TheCircle;

public class Doc
{
    public string Id; public JsonElement F;
    public static Doc From(JsonElement d)
    {
        var n = d.GetProperty("name").GetString();
        return new Doc { Id = n[(n.LastIndexOf('/') + 1)..], F = d.TryGetProperty("fields", out var f) ? f.Clone() : JsonDocument.Parse("{}").RootElement };
    }
    public string S(string k) => F.TryGetProperty(k, out var v) && v.TryGetProperty("stringValue", out var s) ? s.GetString() : "";
    public long L(string k) => F.TryGetProperty(k, out var v) && v.TryGetProperty("integerValue", out var s) && long.TryParse(s.GetString(), out var n) ? n : 0;
    public bool B(string k) => F.TryGetProperty(k, out var v) && v.TryGetProperty("booleanValue", out var s) && s.GetBoolean();
    public Dictionary<string, string> Map(string k)
    {
        var r = new Dictionary<string, string>();
        if (F.TryGetProperty(k, out var v) && v.TryGetProperty("mapValue", out var m) && m.TryGetProperty("fields", out var f))
            foreach (var p in f.EnumerateObject()) r[p.Name] = p.Value.TryGetProperty("stringValue", out var s) ? s.GetString() : "";
        return r;
    }
}

public static class Cloud
{
    static readonly HttpClient H = new(); static string tok; static DateTime exp;
    static string Root => $"https://firestore.googleapis.com/v1/projects/{Cfg.Project}/databases/(default)/documents/groups";
    static async Task<string> Send(HttpMethod m, string url, string body = null)
    {
        if (tok == null || DateTime.UtcNow > exp)
        {
            var r0 = await H.PostAsync($"https://identitytoolkit.googleapis.com/v1/accounts:signUp?key={Cfg.ApiKey}", new StringContent("{\"returnSecureToken\":true}", Encoding.UTF8, "application/json"));
            r0.EnsureSuccessStatusCode(); using var d = JsonDocument.Parse(await r0.Content.ReadAsStringAsync());
            tok = d.RootElement.GetProperty("idToken").GetString(); exp = DateTime.UtcNow.AddMinutes(50);
        }
        var q = new HttpRequestMessage(m, url); q.Headers.Authorization = new("Bearer", tok);
        if (body != null) q.Content = new StringContent(body, Encoding.UTF8, "application/json");
        var r = await H.SendAsync(q); var s = await r.Content.ReadAsStringAsync();
        if (!r.IsSuccessStatusCode) { if ((int)r.StatusCode == 401) tok = null; throw new Exception(s); }
        return s;
    }
    static object V(object o) => o switch { long l => new { integerValue = l.ToString() }, int i => new { integerValue = i.ToString() }, bool b => new { booleanValue = b }, _ => new { stringValue = o?.ToString() ?? "" } };
    public static async Task Put(string path, Dictionary<string, object> f, params string[] mask)
    {
        var url = $"{Root}/{Hub.Code}/{path}" + (mask.Length > 0 ? "?" + string.Join("&", mask.Select(x => "updateMask.fieldPaths=" + x)) : "");
        await Send(HttpMethod.Patch, url, JsonSerializer.Serialize(new { fields = f.ToDictionary(k => k.Key, k => V(k.Value)) }));
    }
    public static async Task SetMap(string path, string field, string key, string val) =>
        await Send(HttpMethod.Patch, $"{Root}/{Hub.Code}/{path}?updateMask.fieldPaths={field}.{key}",
            JsonSerializer.Serialize(new { fields = new Dictionary<string, object> { [field] = new { mapValue = new { fields = new Dictionary<string, object> { [key] = new { stringValue = val } } } } } }));
    public static Task Delete(string path) => Send(HttpMethod.Delete, $"{Root}/{Hub.Code}/{path}");
    public static async Task<List<Doc>> List(string col, string order = null, int n = 300)
    {
        var s = await Send(HttpMethod.Get, $"{Root}/{Hub.Code}/{col}?pageSize={n}" + (order != null ? "&orderBy=" + Uri.EscapeDataString(order) : ""));
        using var d = JsonDocument.Parse(s);
        return d.RootElement.TryGetProperty("documents", out var ds) ? ds.EnumerateArray().Select(Doc.From).ToList() : new();
    }
    public static async Task<string> GetGroup(string code)
    {
        using var d = JsonDocument.Parse(await Send(HttpMethod.Get, $"{Root}/{code}"));
        return d.RootElement.GetProperty("fields").GetProperty("name").GetProperty("stringValue").GetString();
    }
    public static Task PutGroupRaw(string code, string name) => PutGroup(code, name);
    public static Task PutGroup(string code, string name) => Send(HttpMethod.Patch, $"{Root}/{code}", JsonSerializer.Serialize(new { fields = new { name = new { stringValue = name } } }));
}

public static class Hub
{
    public static string Code => Preferences.Get("code", "");
    public static string Me => Preferences.Get("me", "");
    public static string Name => Preferences.Get("name", "");
    public static string Circle => Preferences.Get("circle", "");
    public static bool Joined => Code != "" && Me != "";
    public static List<Doc> Members = new(), Events = new(), Msgs = new();
    public static bool Foreground, ChatOpen; public static event Action Updated;
    static bool running; static string sig = "";
    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public static void Start()
    {
        if (running || !Joined) return; running = true;
        Task.Run(async () => { while (true) { await Poll(); await Task.Delay(Foreground ? 4000 : 15000); } });
    }
    public static async Task Poll()
    {
        try
        {
            var m = await Cloud.List("members"); var e = await Cloud.List("events"); var c = await Cloud.List("messages", "t desc", 150);
            Members = m; Events = e; Msgs = c.OrderBy(x => x.L("t")).ToList();
            await Cloud.Put($"members/{Me}", new() { ["seen"] = Now }, "seen");
            Notify();
            var s = string.Join("|", e.Select(x => x.F.GetRawText())) + string.Join("|", Msgs.Select(x => x.F.GetRawText())) + string.Join("|", m.Select(x => x.Id + x.S("name") + (Now - x.L("seen") < 60000) + x.L("lastRead")));
            if (s != sig) { sig = s; MainThread.BeginInvokeOnMainThread(() => Updated?.Invoke()); }
        }
        catch { }
    }
    static void Notify()
    {
        long lm = Preferences.Get("lastMsg", 0L), le = Preferences.Get("lastEv", 0L), now = Now;
        foreach (var m in Msgs.Where(m => m.L("t") > lm && m.S("from") != Me && !ChatOpen))
            Notifier.Show(m.Id, m.S("name"), m.S("eventId") != "" ? "📅 Shared an event" : m.S("text"), "chat");
        if (Msgs.Count > 0) Preferences.Set("lastMsg", Math.Max(lm, Msgs.Max(m => m.L("t"))));
        foreach (var e in Events.Where(e => e.L("createdAt") > le && e.S("by") != Me && e.B("notify")))
            Notifier.Show("ev" + e.Id, "New event: " + e.S("title"), T.Dt(e.L("when")), "events");
        if (Events.Count > 0) Preferences.Set("lastEv", Math.Max(le, Events.Max(e => e.L("createdAt"))));
        foreach (var e in Events)
        {
            int rem = Ev.Rem(e); long w = e.L("when"); var k = $"fired_{e.Id}_{rem}";
            if (rem > 0 && now >= w - rem * 60000L && now < w && !Preferences.Get(k, false))
            { Preferences.Set(k, true); Notifier.Show(k, "⏰ " + e.S("title"), $"Starts {T.Dt(w)} ({Ev.RemText(rem)})", "events"); }
        }
    }
}

public static class T
{
    public static readonly Color Bg = Color.FromArgb("#0E0E12"), Card = Color.FromArgb("#1B1C22"), Item = Color.FromArgb("#262730"), Muted = Color.FromArgb("#9A9AA5"),
        Red = Color.FromArgb("#EF4444"), Btn = Color.FromArgb("#8B2B33"), Green = Color.FromArgb("#22C55E"), Orange = Color.FromArgb("#F97316"), Yellow = Color.FromArgb("#EAB308");
    public static Label L(string t, double s = 14, Color c = null, bool b = false) => new() { Text = t, FontSize = s, TextColor = c ?? Colors.White, FontAttributes = b ? FontAttributes.Bold : FontAttributes.None };
    public static Border Box(View c, Color bg = null, double pad = 16, double r = 18) => new() { Content = c, BackgroundColor = bg ?? Card, Padding = pad, StrokeShape = new RoundRectangle { CornerRadius = r }, Stroke = bg ?? Card };
    public static Button B(string t, Action a, Color bg = null)
    { var b = new Button { Text = t, BackgroundColor = bg ?? Item, TextColor = Colors.White, CornerRadius = 14, HeightRequest = 48 }; b.Clicked += (s, e) => a(); return b; }
    public static Border Pill(string t, Color fg, Color bg) => Box(L(t, 13, fg, true), bg, 6, 12);
    public static View Ring(string name, Color c, double s = 46)
    {
        var l = L(string.IsNullOrEmpty(name) ? "?" : name[..1].ToUpper(), 18, null, true); l.HorizontalOptions = LayoutOptions.Center; l.VerticalOptions = LayoutOptions.Center;
        return new Border { Content = l, WidthRequest = s, HeightRequest = s, StrokeShape = new RoundRectangle { CornerRadius = s / 2 }, Stroke = c, StrokeThickness = 3, BackgroundColor = Item };
    }
    public static string Dt(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("d MMMM · HH:mm");
    public static string Ago(long ms) { var m = (Hub.Now - ms) / 60000; return m < 1 ? "just now" : m < 60 ? $"{m} minutes ago" : m < 1440 ? $"{m / 60} hours ago" : $"{m / 1440} days ago"; }
    public static string Nm(string id) => Hub.Members.FirstOrDefault(x => x.Id == id)?.S("name") ?? "Someone";
}

public static class Ev
{
    public static int Cnt(Doc e, string v) => e.Map("votes").Values.Count(x => x == v);
    public static bool Confirmed(Doc e) => !e.B("voting") || Cnt(e, "yes") >= Hub.Members.Count / 2 + 1;
    public static int Rem(Doc e) => Preferences.Get("rem_" + e.Id, (int)e.L("remind"));
    public static string RemText(int m) => m <= 0 ? "None" : m < 60 ? $"{m} min before" : m < 1440 ? $"{m / 60} hour{(m >= 120 ? "s" : "")} before" : $"{m / 1440} day{(m >= 2880 ? "s" : "")} before";
    public static async Task Vote(Doc e, string v) { await Cloud.SetMap("events/" + e.Id, "votes", Hub.Me, v); await Hub.Poll(); }
    public static View Counts(Doc e)
    {
        var h = new HorizontalStackLayout { Spacing = 6 };
        if (Cnt(e, "yes") > 0) h.Add(T.Pill($"{Cnt(e, "yes")} Yes", T.Green, Color.FromArgb("#123A27")));
        if (Cnt(e, "maybe") > 0) h.Add(T.Pill($"{Cnt(e, "maybe")} Maybe", T.Orange, Color.FromArgb("#3A2214")));
        if (Cnt(e, "no") > 0) h.Add(T.Pill($"{Cnt(e, "no")} No", T.Red, Color.FromArgb("#3A1618")));
        return h;
    }
    public static View Resp(Doc e)
    {
        var mine = e.Map("votes").GetValueOrDefault(Hub.Me); var g = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) } };
        var o = new[] { ("yes", "Yes", "#2E7D4F"), ("maybe", "Maybe", "#8A6D1F"), ("no", "No", "#8B2B33") }; var dim = new[] { "#1F4A33", "#5E4D1F", "#5E2B33" };
        for (int i = 0; i < 3; i++) { var k = o[i].Item1; var b = T.B(o[i].Item2, async () => await Vote(e, k), Color.FromArgb(mine == k ? o[i].Item3 : dim[i])); b.HeightRequest = 44; g.Add(b, i); }
        return g;
    }
    public static async Task<int> PickRem(Page p, int cur)
    {
        var o = new[] { "None", "15 min", "30 min", "1 hour", "2 hours", "1 day", "Custom" }; var m = new[] { 0, 15, 30, 60, 120, 1440 };
        var c = await p.DisplayActionSheet("Reminder", "Cancel", null, o); int i = Array.IndexOf(o, c);
        if (i >= 0 && i < 6) return m[i];
        if (c == "Custom") { var s = await p.DisplayPromptAsync("Custom reminder", "Minutes before", keyboard: Keyboard.Numeric); if (int.TryParse(s, out var n)) return n; }
        return cur;
    }
}

public abstract class Tab : ContentPage
{
    protected Tab(string t) { Title = t; BackgroundColor = T.Bg; Hub.Updated += Refresh; }
    protected abstract void Fill(VerticalStackLayout v);
    protected void Refresh() { var v = new VerticalStackLayout { Padding = 16, Spacing = 12 }; Fill(v); Content = new ScrollView { Content = v }; }
    protected override void OnAppearing() { base.OnAppearing(); Refresh(); }
}

public class JoinPage : ContentPage
{
    readonly Entry name = new() { Placeholder = "Your name" }, code = new() { Placeholder = "Invite code", Keyboard = Keyboard.Text }, circle = new() { Placeholder = "Circle name (only if creating)", Text = "The Circle" };
    public JoinPage()
    {
        Title = "The Circle"; BackgroundColor = T.Bg;
        Content = new ScrollView { Content = new VerticalStackLayout { Padding = 20, Spacing = 10, Children = {
            T.L("The Circle", 32, null, true), T.L("Your private group.", 15, T.Muted), T.L("YOUR NAME", 11, T.Muted, true), name,
            T.L("JOIN WITH INVITE CODE", 11, T.Muted, true), code, T.B("Join circle", () => Go(false), T.Btn),
            T.L("OR START A NEW CIRCLE", 11, T.Muted, true), circle, T.B("Create new circle", () => Go(true)) } } };
    }
    async void Go(bool create)
    {
        try
        {
            var nm = (name.Text ?? "").Trim(); if (nm == "") { await DisplayAlert("Name", "Enter your name first", "OK"); return; }
            string c, cn;
            if (create) { var rnd = new Random(); c = new string(Enumerable.Range(0, 6).Select(_ => "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"[rnd.Next(32)]).ToArray()); cn = string.IsNullOrWhiteSpace(circle.Text) ? "The Circle" : circle.Text; await Cloud.PutGroupRaw(c, cn); }
            else { c = (code.Text ?? "").Trim().ToUpper(); cn = await Cloud.GetGroup(c); }
            var me = "u" + Guid.NewGuid().ToString("N");
            Preferences.Set("code", c); Preferences.Set("me", me); Preferences.Set("name", nm); Preferences.Set("circle", cn);
            Preferences.Set("lastMsg", Hub.Now); Preferences.Set("lastEv", Hub.Now);
            await Cloud.Put($"members/{me}", new() { ["name"] = nm, ["seen"] = Hub.Now, ["lastRead"] = Hub.Now });
            Hub.Start(); Notifier.StartSync(Android.App.Application.Context); App.Show();
        }
        catch (Exception e) { Preferences.Remove("code"); Preferences.Remove("me"); await DisplayAlert("Couldn't join", e.Message.Length > 200 ? e.Message[..200] : e.Message, "OK"); }
    }
}

public class HomePage : Tab
{
    public HomePage() : base("Home") { }
    protected override void Fill(VerticalStackLayout v)
    {
        var ms = Hub.Members; int on = ms.Count(m => Hub.Now - m.L("seen") < 60000);
        v.Add(T.L($"YOUR PRIVATE GROUP · {ms.Count} MEMBERS", 11, T.Muted, true)); v.Add(T.L(Hub.Circle, 30, null, true)); v.Add(T.L($"Welcome back, {Hub.Name}.", 15, T.Muted));
        var inv = T.Box(new HorizontalStackLayout { Spacing = 10, Children = { T.L("Invite code", 13, T.Muted), T.L(Hub.Code, 18, T.Red, true), T.L("tap to copy", 11, T.Muted) } }, T.Card, 12, 14);
        inv.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => { await Clipboard.Default.SetTextAsync(Hub.Code); await DisplayAlert("Copied", "Send this code to your friends.", "OK"); }) });
        v.Add(inv);
        v.Add(T.L("Your Circle", 18, null, true));
        var fl = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, JustifyContent = Microsoft.Maui.Layouts.FlexJustify.Start };
        foreach (var m in ms) { var r = T.Ring(m.S("name"), Hub.Now - m.L("seen") < 60000 ? T.Green : Colors.Gray); r.Margin = new Thickness(0, 0, 10, 10); fl.Add(r); }
        v.Add(T.Box(new VerticalStackLayout { Spacing = 8, Children = { fl, T.L($"{on} online · {ms.Count - on} away", 13, T.Muted) } }));
        var nx = Hub.Events.Where(e => e.L("when") > Hub.Now).OrderBy(e => e.L("when")).FirstOrDefault();
        if (nx != null)
        {
            v.Add(T.L("Next event", 18, null, true));
            var top = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } }; top.Add(T.L(nx.S("title"), 20, null, true), 0);
            top.Add(Ev.Confirmed(nx) ? T.Pill("Confirmed", T.Green, Color.FromArgb("#123A27")) : T.Pill("Voting open", T.Orange, Color.FromArgb("#3A2214")), 1);
            var card = T.Box(new VerticalStackLayout { Spacing = 8, Children = { top, T.L(T.Dt(nx.L("when")), 14, T.Muted), Ev.Counts(nx) } }); var id = nx.Id;
            card.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => Navigation.PushAsync(new EventPage(id))) }); v.Add(card);
        }
        v.Add(T.L("Recent activity", 18, null, true));
        var act = Hub.Events.Select(e => (t: e.L("createdAt"), s: $"{T.Nm(e.S("by"))} created {e.S("title")}", n: T.Nm(e.S("by"))))
            .Concat(Hub.Msgs.Select(m => (t: m.L("t"), s: $"{m.S("name")} sent a message", n: m.S("name")))).OrderByDescending(x => x.t).Take(4).ToList();
        var al = new VerticalStackLayout { Spacing = 12 };
        foreach (var a in act) { var row = new HorizontalStackLayout { Spacing = 12 }; row.Add(T.Ring(a.n, Colors.Transparent, 40)); row.Add(new VerticalStackLayout { Children = { T.L(a.s, 15), T.L(T.Ago(a.t), 12, T.Muted) } }); al.Add(row); }
        if (!act.Any()) al.Add(T.L("Nothing yet. Create the first event or say hi in the chat.", 13, T.Muted));
        v.Add(T.Box(al));
        var g = new Grid { ColumnSpacing = 10, ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) } };
        g.Add(T.B("+  Create event", () => Navigation.PushAsync(new CreateEventPage()), T.Btn), 0); g.Add(T.B("Open chat", () => App.Tabs.CurrentPage = App.Tabs.Children[2]), 1); v.Add(g);
    }
}

public class EventsPage : Tab
{
    public EventsPage() : base("Events") { }
    View Card(Doc e, bool vote)
    {
        var top = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } }; top.Add(T.L(e.S("title"), 18, null, true), 0);
        top.Add(vote ? T.Pill("Voting open", T.Orange, Color.FromArgb("#3A2214")) : T.Pill("Confirmed", T.Green, Color.FromArgb("#123A27")), 1);
        var col = new VerticalStackLayout { Spacing = 8, Children = { top, T.L(T.Dt(e.L("when")), 14, T.Muted) } };
        if (vote) col.Add(T.L("Proposed by " + T.Nm(e.S("by")), 13, T.Muted));
        col.Add(Ev.Counts(e)); if (vote) { col.Add(T.L("Your response", 16, null, true)); col.Add(Ev.Resp(e)); } else col.Add(T.L("Tap to view details", 12, T.Muted));
        var b = T.Box(col); var id = e.Id; b.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => Navigation.PushAsync(new EventPage(id))) }); return b;
    }
    protected override void Fill(VerticalStackLayout v)
    {
        var top = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } }; top.Add(T.L("Events", 28, null, true), 0);
        top.Add(T.B("+ New", () => Navigation.PushAsync(new CreateEventPage()), T.Btn), 1); v.Add(top);
        var fut = Hub.Events.Where(e => e.L("when") > Hub.Now - 3600000).OrderBy(e => e.L("when")).ToList();
        var wait = fut.Where(e => !Ev.Confirmed(e)).ToList(); var up = fut.Where(Ev.Confirmed).ToList();
        if (wait.Any()) { v.Add(T.L("Waiting for votes", 18, null, true)); foreach (var e in wait) v.Add(Card(e, true)); }
        v.Add(T.L("Upcoming events", 18, null, true)); foreach (var e in up) v.Add(Card(e, false));
        if (!up.Any() && !wait.Any()) v.Add(T.L("No events yet. Tap + New.", 13, T.Muted));
    }
}

public class EventPage : Tab
{
    readonly string id; Doc E => Hub.Events.FirstOrDefault(x => x.Id == id);
    public EventPage(string id) : base("Event details") { this.id = id; }
    protected override void Fill(VerticalStackLayout v)
    {
        var e = E; if (e == null) { v.Add(T.L("This event no longer exists.", 14, T.Muted)); return; }
        var info = new VerticalStackLayout { Spacing = 8, Children = { Ev.Confirmed(e) ? T.Pill("Confirmed", T.Green, Color.FromArgb("#123A27")) : T.Pill("Voting open", T.Orange, Color.FromArgb("#3A2214")), T.L(e.S("title"), 26, null, true), T.L(T.Dt(e.L("when")), 15, T.Muted) } };
        if (e.S("loc") != "") info.Add(T.L("Location: " + e.S("loc"), 15, T.Muted)); if (e.S("desc") != "") info.Add(T.L(e.S("desc"), 14));
        v.Add(T.Box(info));
        v.Add(T.L("Members", 18, null, true)); var votes = e.Map("votes"); var fl = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        foreach (var m in Hub.Members) { var c = votes.GetValueOrDefault(m.Id) switch { "yes" => T.Green, "maybe" => T.Yellow, "no" => T.Red, _ => Colors.Gray }; var r = T.Ring(m.S("name"), c); r.Margin = new Thickness(0, 0, 10, 10); fl.Add(r); }
        v.Add(T.Box(new VerticalStackLayout { Spacing = 8, Children = { fl, Ev.Counts(e), T.L("Green = Yes · Yellow = Maybe · Red = No · Grey = No response", 12, T.Muted) } }));
        v.Add(T.L("Your response", 18, null, true)); v.Add(Ev.Resp(e));
        var rem = T.Box(new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, Children = { T.L("🔔 Reminder", 17, null, true) } }, T.Card, 16, 16);
        ((Grid)rem.Content).Add(T.L(Ev.RemText(Ev.Rem(e)), 14), 1);
        rem.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => { Preferences.Set("rem_" + id, await Ev.PickRem(this, Ev.Rem(e))); Refresh(); }) }); v.Add(rem);
        v.Add(T.B("Share in group chat", async () => { await ChatPage.Send("", id); await Navigation.PopToRootAsync(); App.Tabs.CurrentPage = App.Tabs.Children[2]; }));
        if (e.S("by") == Hub.Me) v.Add(T.B("Delete event", async () => { await Cloud.Delete("events/" + id); await Hub.Poll(); await Navigation.PopAsync(); }, T.Btn));
    }
}

public class CreateEventPage : ContentPage
{
    int rem = 60;
    public CreateEventPage()
    {
        Title = "Create event"; BackgroundColor = T.Bg;
        var name = new Entry { Placeholder = "Event name" }; var desc = new Editor { Placeholder = "Description", HeightRequest = 80 }; var loc = new Entry { Placeholder = "Location (optional)" };
        var date = new DatePicker { Date = DateTime.Today.AddDays(1) }; var time = new TimePicker { Time = new TimeSpan(19, 0, 0) };
        var vote = new Switch { IsToggled = true, OnColor = T.Red }; var share = new Switch { IsToggled = true, OnColor = T.Red }; var notify = new Switch { IsToggled = true, OnColor = T.Red };
        var rb = T.B("Reminder: " + Ev.RemText(rem), () => { }); rb.Clicked += async (s, e) => { rem = await Ev.PickRem(this, rem); rb.Text = "Reminder: " + Ev.RemText(rem); };
        View Row(string t, Switch s) => new HorizontalStackLayout { Spacing = 10, Children = { s, new Label { Text = t, VerticalOptions = LayoutOptions.Center } } };
        Content = new ScrollView { Content = new VerticalStackLayout { Padding = 16, Spacing = 8, Children = { name, desc, new Label { Text = "Date & time", TextColor = T.Muted }, date, time, loc, rb,
            Row("Allow voting", vote), Row("Share in group chat", share), Row("Notify members", notify),
            T.B("Create event", async () => {
                if (string.IsNullOrWhiteSpace(name.Text)) return;
                var when = new DateTimeOffset((date.Date ?? DateTime.Today).Date + time.Time, TimeZoneInfo.Local.GetUtcOffset((date.Date ?? DateTime.Today).Date + time.Time)).ToUnixTimeMilliseconds();
                var id = Guid.NewGuid().ToString("N");
                await Cloud.Put("events/" + id, new() { ["title"] = name.Text, ["desc"] = desc.Text ?? "", ["loc"] = loc.Text ?? "", ["when"] = when, ["remind"] = rem, ["voting"] = vote.IsToggled, ["notify"] = notify.IsToggled, ["by"] = Hub.Me, ["createdAt"] = Hub.Now });
                if (share.IsToggled) await ChatPage.Send("", id);
                await Hub.Poll(); await Navigation.PopAsync(); }, T.Btn) } } };
    }
}

public class ChatPage : ContentPage
{
    readonly VerticalStackLayout list = new() { Spacing = 8, Padding = new Thickness(12, 8) }, pin = new();
    readonly ScrollView sv = new(); readonly Entry box = new() { Placeholder = "Write a message...", HorizontalOptions = LayoutOptions.Fill }, search = new() { Placeholder = "Search messages", IsVisible = false };
    readonly Label replyBar = T.L("", 12, T.Muted); Doc replying; string sig = "";
    public ChatPage()
    {
        Title = "Chat"; BackgroundColor = T.Bg; sv.Content = list;
        var head = new Grid { Padding = new Thickness(16, 8), ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
        head.Add(new VerticalStackLayout { Children = { T.L(Hub.Circle, 22, null, true), T.L("members", 12, T.Muted) } }, 0);
        head.Add(T.B("🔍", () => { search.IsVisible = !search.IsVisible; search.Text = ""; }), 1);
        var send = T.B("➤", async () => { var t = (box.Text ?? "").Trim(); if (t == "") return; box.Text = ""; await Send(t, "", replying); replying = null; replyBar.Text = ""; await Hub.Poll(); }, T.Btn); send.WidthRequest = 56;
        var input = new Grid { Padding = 10, ColumnSpacing = 8, ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) } };
        var plus = T.B("+", async () => { var ev = Hub.Events.OrderBy(e => e.L("when")).Where(e => e.L("when") > Hub.Now).ToList(); var c = await DisplayActionSheet("Share an event", "Cancel", null, ev.Select(e => e.S("title")).ToArray());
            var x = ev.FirstOrDefault(e => e.S("title") == c); if (x != null) { await Send("", x.Id); await Hub.Poll(); } }); plus.WidthRequest = 48;
        input.Add(plus, 0); input.Add(box, 1); input.Add(send, 2);
        search.TextChanged += (s, e) => Draw(true);
        var g = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto) } };
        g.Add(head, 0, 0); g.Add(search, 0, 1); g.Add(pin, 0, 2); g.Add(sv, 0, 3); g.Add(replyBar, 0, 4); g.Add(input, 0, 5); Content = g;
        Hub.Updated += () => Draw(false);
    }
    public static async Task Send(string text, string eventId, Doc reply = null)
    {
        var t = Hub.Now;
        await Cloud.Put("messages/" + Guid.NewGuid().ToString("N"), new() { ["from"] = Hub.Me, ["name"] = Hub.Name, ["text"] = text, ["t"] = t, ["eventId"] = eventId, ["reply"] = reply == null ? "" : reply.S("name") + ": " + reply.S("text") });
        Preferences.Set("lastMsg", Math.Max(Preferences.Get("lastMsg", 0L), t)); await Hub.Poll();
    }
    protected override void OnAppearing() { base.OnAppearing(); Hub.ChatOpen = true; Draw(true); }
    protected override void OnDisappearing() { base.OnDisappearing(); Hub.ChatOpen = false; }
    async void Draw(bool force)
    {
        var msgs = Hub.Msgs; var q = (search.Text ?? "").Trim();
        var s = string.Join("|", msgs.Select(m => m.Id + m.S("pinned") + string.Join(",", m.Map("react").Values))) + q + string.Join(",", Hub.Members.Select(m => m.L("lastRead")));
        if (!force && s == sig) return; sig = s;
        pin.Clear(); var p = msgs.LastOrDefault(m => m.B("pinned"));
        if (p != null) pin.Add(new Grid { Padding = new Thickness(12, 0), Children = { T.Box(new VerticalStackLayout { Children = { T.L("📌 PINNED MESSAGE", 12, T.Red, true), T.L(p.S("text"), 14) } }, T.Item, 12, 14) } });
        list.Clear(); string day = "";
        foreach (var m in msgs.Where(m => q == "" || m.S("text").Contains(q, StringComparison.OrdinalIgnoreCase)))
        {
            var dt = DateTimeOffset.FromUnixTimeMilliseconds(m.L("t")).LocalDateTime; var dl = dt.Date == DateTime.Today ? "TODAY" : dt.ToString("d MMMM").ToUpper();
            if (dl != day) { day = dl; var dd = T.L(dl, 12, T.Muted); dd.HorizontalOptions = LayoutOptions.Center; list.Add(dd); }
            bool mine = m.S("from") == Hub.Me; var col = new VerticalStackLayout { Spacing = 3 };
            if (!mine) col.Add(T.L(m.S("name"), 14, T.Red, true));
            if (m.S("reply") != "") col.Add(T.Box(T.L(m.S("reply"), 12, T.Muted), Color.FromArgb("#00000040"), 6, 8));
            if (m.S("eventId") != "")
            {
                var e = Hub.Events.FirstOrDefault(x => x.Id == m.S("eventId")); var eid = m.S("eventId");
                col.Add(T.L("📅 EVENT SHARED", 12, T.Red, true)); col.Add(T.L(e?.S("title") ?? "Event", 18, null, true)); if (e != null) col.Add(T.L(T.Dt(e.L("when")), 13, T.Muted)); col.Add(T.L("View event →", 14));
                col.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => Navigation.PushAsync(new EventPage(eid))) });
            }
            else col.Add(T.L(m.S("text"), 16));
            bool seen = mine && Hub.Members.Any(x => x.Id != Hub.Me && x.L("lastRead") >= m.L("t"));
            col.Add(T.L(dt.ToString("HH:mm") + (seen ? " · Seen" : ""), 11, T.Muted));
            var rs = m.Map("react").Values.Where(x => x != "").GroupBy(x => x).Select(g => g.Key + (g.Count() > 1 ? " " + g.Count() : "")).ToList();
            if (rs.Any()) col.Add(T.L(string.Join("  ", rs), 14));
            var b = T.Box(col, mine ? T.Btn : T.Item, 12, 16); b.MaximumWidthRequest = 280; b.HorizontalOptions = mine ? LayoutOptions.End : LayoutOptions.Start; var mm = m;
            b.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => Menu(mm)) }); list.Add(b);
        }
        long mx = msgs.Count > 0 ? msgs.Max(m => m.L("t")) : 0;
        if (mx > Preferences.Get("myRead", 0L)) { Preferences.Set("myRead", mx); try { await Cloud.Put($"members/{Hub.Me}", new() { ["lastRead"] = mx }, "lastRead"); } catch { } }
        if (list.Count > 0) { await Task.Delay(60); try { await sv.ScrollToAsync(list.Children.Last() as Element, ScrollToPosition.End, false); } catch { } }
    }
    async void Menu(Doc m)
    {
        var c = await DisplayActionSheet("Message", "Cancel", null, "Reply", "React", m.B("pinned") ? "Unpin" : "Pin", "Copy");
        if (c == "Reply") { replying = m; replyBar.Text = "  ↩ Replying to " + m.S("name") + "  (tap send)"; }
        else if (c == "React") { var em = await DisplayActionSheet("React", "Cancel", null, "👍", "❤️", "😂", "😮", "😢", "🙏"); if (em != null && em != "Cancel") { await Cloud.SetMap("messages/" + m.Id, "react", Hub.Me, m.Map("react").GetValueOrDefault(Hub.Me) == em ? "" : em); await Hub.Poll(); } }
        else if (c == "Pin" || c == "Unpin") { await Cloud.Put("messages/" + m.Id, new() { ["pinned"] = c == "Pin" }, "pinned"); await Hub.Poll(); }
        else if (c == "Copy") await Clipboard.Default.SetTextAsync(m.S("text"));
    }
}
