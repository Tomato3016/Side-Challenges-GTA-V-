// ============================================================================
//  Side Challenges - GTA V SINGLE PLAYER mod (ScriptHookVDotNet v3)
//  - Press F5 to open/close the challenge menu (100 challenges, easy -> extreme)
//  - Each challenge completed = $1,000,000
//  - Complete all 100 = $1,000,000,000 bonus
//  - Up to 3 closest challenges are tracked on screen (right side)
//  - Progress is saved to scripts\SideChallenges.save
//
//  Menu controls: Up/Down = move, PageUp/PageDown = next/prev page, F5/Backspace = close
//  Install: put this file in  <GTA V folder>\scripts\SideChallenges.cs
//  Requires: ScriptHookV + ScriptHookVDotNet v3. SINGLE PLAYER ONLY (never use in GTA Online).
// ============================================================================

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;

public class SideChallenges : Script
{
    const int REWARD = 1000000;
    const int BONUS = 1000000000;
    const int ROWS = 12;

    // stat categories
    const int KILLS = 0, HEADSHOTS = 1, DRIVE = 2, SPEED = 3, RUN = 4,
              WANTED = 5, FLY = 6, SWIM = 7, HOP = 8, ALTITUDE = 9;
    const int CATS = 10;

    // 10 tiers per category -> 100 challenges (internal units: meters, mph, seconds, counts)
    static readonly double[][] Targets = new double[][]
    {
        /* KILLS     */ new double[]{5,10,20,35,50,75,100,150,250,500},
        /* HEADSHOTS */ new double[]{1,3,5,10,20,35,50,75,100,200},
        /* DRIVE m   */ new double[]{500,1000,2000,5000,10000,20000,35000,50000,75000,100000},
        /* SPEED mph */ new double[]{50,70,90,110,130,150,170,190,210,230},
        /* RUN m     */ new double[]{200,500,1000,2000,3000,5000,8000,12000,18000,25000},
        /* WANTED s  */ new double[]{30,60,120,180,300,480,720,1080,1500,2400},
        /* FLY m     */ new double[]{500,1000,2000,5000,10000,20000,35000,50000,75000,100000},
        /* SWIM m    */ new double[]{25,50,100,200,350,500,800,1200,2000,3000},
        /* HOP       */ new double[]{1,2,3,5,8,12,18,25,40,60},
        /* ALT m     */ new double[]{25,50,100,200,350,500,750,1000,1500,2000},
    };

    class Challenge
    {
        public int Id;
        public int Cat;
        public int Tier;
        public double Target;
        public string Name;
        public string Difficulty;
        public bool Done;
    }

    readonly List<Challenge> challenges = new List<Challenge>();
    readonly double[] stats = new double[CATS];
    readonly HashSet<int> countedPeds = new HashSet<int>();
    readonly HashSet<int> hoppedVehicles = new HashSet<int>();
    bool bonusPaid = false;

    bool menuOpen = false;
    int sel = 0;

    Vector3 lastPos;
    bool hasLastPos = false;
    int lastVehicleHandle = 0;

    int nextScan = 0, nextCheck = 0, nextSave = 0, nextTrack = 0;
    List<Challenge> tracked = new List<Challenge>();

    readonly string savePath;

    public SideChallenges()
    {
        savePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "scripts", "SideChallenges.save");
        BuildChallenges();
        Load();
        Tick += OnTick;
        KeyDown += OnKeyDown;
        Aborted += (s, e) => Save();
    }

    // ------------------------------------------------------------------ setup
    void BuildChallenges()
    {
        int id = 0;
        for (int tier = 0; tier < 10; tier++)
        {
            for (int cat = 0; cat < CATS; cat++)
            {
                double t = Targets[cat][tier];
                challenges.Add(new Challenge
                {
                    Id = id++,
                    Cat = cat,
                    Tier = tier,
                    Target = t,
                    Name = ChallengeName(cat, t),
                    Difficulty = tier <= 2 ? "EASY" : tier <= 5 ? "MEDIUM" : tier <= 7 ? "HARD" : "EXTREME"
                });
            }
        }
    }

    static string ChallengeName(int cat, double t)
    {
        switch (cat)
        {
            case KILLS: return "Kill " + (int)t + " pedestrians";
            case HEADSHOTS: return "Score " + (int)t + " headshots";
            case DRIVE: return "Drive " + Fmt(cat, t) + " in vehicles";
            case SPEED: return "Hit " + Fmt(cat, t) + " in a road vehicle";
            case RUN: return "Travel " + Fmt(cat, t) + " on foot";
            case WANTED: return "Spend " + Fmt(cat, t) + " wanted";
            case FLY: return "Fly " + Fmt(cat, t) + " in aircraft";
            case SWIM: return "Swim " + Fmt(cat, t);
            case HOP: return "Get into " + (int)t + " different vehicles";
            default: return "Reach " + Fmt(cat, t) + " altitude";
        }
    }

    static string Fmt(int cat, double v)
    {
        switch (cat)
        {
            case DRIVE:
            case RUN:
            case FLY:
                return (v / 1000.0).ToString("0.##", CultureInfo.InvariantCulture) + " km";
            case SPEED: return ((int)v) + " mph";
            case SWIM:
            case ALTITUDE: return ((int)v) + " m";
            case WANTED:
                int s = (int)v;
                return (s / 60) + ":" + (s % 60).ToString("00");
            default: return ((int)v).ToString();
        }
    }

    // ------------------------------------------------------------------ main loop
    void OnTick(object sender, EventArgs e)
    {
        Ped player = Game.Player.Character;
        if (player == null || !player.Exists()) return;

        float dt = Game.LastFrameTime;

        if (!Game.IsPaused && player.IsAlive)
        {
            UpdateMovementStats(player, dt);

            if (Game.Player.WantedLevel > 0)
                stats[WANTED] += dt;

            if (Game.GameTime >= nextScan)
            {
                nextScan = Game.GameTime + 200;
                ScanKills(player);
            }
        }

        if (Game.GameTime >= nextCheck)
        {
            nextCheck = Game.GameTime + 500;
            CheckCompletions();
        }

        if (Game.GameTime >= nextSave)
        {
            nextSave = Game.GameTime + 30000;
            Save();
        }

        if (Game.GameTime >= nextTrack)
        {
            nextTrack = Game.GameTime + 1000;
            RefreshTracked();
        }

        if (menuOpen) DrawMenu();
        else DrawTracker();
    }

    void UpdateMovementStats(Ped player, float dt)
    {
        Vector3 pos = player.Position;
        float d = 0f;
        if (hasLastPos)
        {
            d = pos.DistanceTo(lastPos);
            if (d > 30f) d = 0f; // teleport / respawn / loading
        }
        lastPos = pos;
        hasLastPos = true;

        Vehicle veh = player.CurrentVehicle;
        if (veh != null && veh.Exists() && player.IsInVehicle())
        {
            bool driver = veh.Driver == player;

            if (driver && veh.Handle != lastVehicleHandle)
            {
                if (hoppedVehicles.Add(veh.Handle)) stats[HOP] += 1;
            }
            lastVehicleHandle = veh.Handle;

            if (!driver) return;

            bool aircraft = veh.Model.IsPlane || veh.Model.IsHelicopter;
            if (aircraft)
            {
                stats[FLY] += d;
                double alt = veh.HeightAboveGround;
                if (alt > stats[ALTITUDE]) stats[ALTITUDE] = alt;
            }
            else
            {
                stats[DRIVE] += d;
                if (!veh.Model.IsBoat)
                {
                    double mph = veh.Speed * 2.23694;
                    if (mph > stats[SPEED] && !veh.IsInAir) stats[SPEED] = mph;
                }
            }
        }
        else
        {
            lastVehicleHandle = 0;
            if (player.IsSwimming) stats[SWIM] += d;
            else if (player.IsOnFoot) stats[RUN] += d;
        }
    }

    void ScanKills(Ped player)
    {
        Ped[] peds = World.GetNearbyPeds(player, 120f);
        foreach (Ped p in peds)
        {
            if (p == null || !p.Exists() || p.Handle == player.Handle) continue;
            if (!p.IsHuman || !p.IsDead) continue;
            if (countedPeds.Contains(p.Handle)) continue;
            if (!Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, p.Handle, player.Handle, true)) continue;

            countedPeds.Add(p.Handle);
            stats[KILLS] += 1;

            OutputArgument bone = new OutputArgument();
            if (Function.Call<bool>(Hash.GET_PED_LAST_DAMAGE_BONE, p.Handle, bone) && bone.GetResult<int>() == 31086)
                stats[HEADSHOTS] += 1;
        }
        if (countedPeds.Count > 3000) countedPeds.Clear();
    }

    // ------------------------------------------------------------------ rewards
    void CheckCompletions()
    {
        bool anyNew = false;
        foreach (Challenge c in challenges)
        {
            if (c.Done) continue;
            if (stats[c.Cat] >= c.Target)
            {
                c.Done = true;
                anyNew = true;
                GiveMoney(REWARD);
                GTA.UI.Screen.ShowSubtitle("~g~CHALLENGE COMPLETE!~s~ " + c.Name + " ~g~+$1,000,000", 5000);
            }
        }

        if (anyNew)
        {
            if (!bonusPaid && challenges.All(c => c.Done))
            {
                bonusPaid = true;
                GiveMoney(BONUS);
                GTA.UI.Screen.ShowSubtitle("~y~ALL 100 CHALLENGES COMPLETE! ~g~+$1,000,000,000", 10000);
            }
            Save();
        }
    }

    static void GiveMoney(int amount)
    {
        long total = (long)Game.Player.Money + amount;
        if (total > int.MaxValue) total = int.MaxValue;
        Game.Player.Money = (int)total;
    }

    // ------------------------------------------------------------------ input
    void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.F5)
        {
            menuOpen = !menuOpen;
            return;
        }
        if (!menuOpen) return;

        switch (e.KeyCode)
        {
            case Keys.Up: sel = (sel - 1 + challenges.Count) % challenges.Count; break;
            case Keys.Down: sel = (sel + 1) % challenges.Count; break;
            case Keys.PageUp: sel = Math.Max(0, sel - ROWS); break;
            case Keys.PageDown: sel = Math.Min(challenges.Count - 1, sel + ROWS); break;
            case Keys.Home: sel = 0; break;
            case Keys.End: sel = challenges.Count - 1; break;
            case Keys.Back: menuOpen = false; break;
        }
    }

    // ------------------------------------------------------------------ drawing
    static void Rect(float x, float y, float w, float h, Color c)
    {
        new ContainerElement(new PointF(x, y), new SizeF(w, h), c).Draw();
    }

    static void Text(string s, float x, float y, float scale, Color c)
    {
        new TextElement(s, new PointF(x, y), scale, c, GTA.UI.Font.ChaletLondon, GTA.UI.Alignment.Left, false, true).Draw();
    }

    static Color DiffColor(string d)
    {
        switch (d)
        {
            case "EASY": return Color.FromArgb(255, 110, 220, 110);
            case "MEDIUM": return Color.FromArgb(255, 240, 210, 70);
            case "HARD": return Color.FromArgb(255, 240, 140, 50);
            default: return Color.FromArgb(255, 235, 70, 70);
        }
    }

    void DrawMenu()
    {
        float x = 330f, y = 50f, w = 620f;
        int done = challenges.Count(c => c.Done);

        Rect(x, y, w, 36f, Color.FromArgb(235, 15, 15, 15));
        Text("SIDE CHALLENGES   " + done + "/100", x + 12f, y + 4f, 0.5f, Color.White);
        Text("F5 close", x + w - 85f, y + 8f, 0.32f, Color.Gray);

        int page = sel / ROWS;
        int start = page * ROWS;
        float rowH = 34f;

        for (int i = 0; i < ROWS; i++)
        {
            int idx = start + i;
            float ry = y + 38f + i * rowH;
            bool isSel = idx == sel;

            Rect(x, ry, w, rowH - 2f, isSel ? Color.FromArgb(225, 45, 45, 70) : Color.FromArgb(190, 20, 20, 20));
            if (idx >= challenges.Count) continue;

            Challenge c = challenges[idx];
            double cur = Math.Min(stats[c.Cat], c.Target);
            float frac = (float)(cur / c.Target);

            Text(c.Done ? "[X]" : "[  ]", x + 8f, ry + 5f, 0.36f, c.Done ? Color.LimeGreen : Color.White);
            Text((idx + 1) + ". " + c.Name, x + 48f, ry + 5f, 0.36f, c.Done ? Color.Gray : Color.White);
            Text(c.Difficulty, x + 440f, ry + 5f, 0.32f, DiffColor(c.Difficulty));

            string prog = c.Done ? "DONE" : Fmt(c.Cat, cur) + " / " + Fmt(c.Cat, c.Target);
            Text(prog, x + 505f, ry + 5f, 0.28f, c.Done ? Color.LimeGreen : Color.LightGray);

            // progress bar
            Rect(x + 48f, ry + rowH - 7f, 380f, 3f, Color.FromArgb(120, 255, 255, 255));
            Rect(x + 48f, ry + rowH - 7f, 380f * frac, 3f, c.Done ? Color.LimeGreen : DiffColor(c.Difficulty));
        }

        float fy = y + 38f + ROWS * rowH;
        Rect(x, fy, w, 30f, Color.FromArgb(235, 15, 15, 15));
        Text("Up/Down: move   PageUp/PageDown: page   Reward: $1,000,000 each   All 100: $1,000,000,000",
             x + 10f, fy + 6f, 0.27f, Color.Gray);
    }

    void RefreshTracked()
    {
        tracked = challenges
            .Where(c => !c.Done)
            .OrderByDescending(c => stats[c.Cat] / c.Target)
            .Take(3)
            .ToList();
    }

    void DrawTracker()
    {
        if (tracked.Count == 0) return;

        float w = 270f;
        float x = GTA.UI.Screen.ScaledWidth - w - 12f;
        float y = 250f;
        int done = challenges.Count(c => c.Done);

        Rect(x, y, w, 24f, Color.FromArgb(170, 10, 10, 10));
        Text("CHALLENGES " + done + "/100  (F5)", x + 8f, y + 3f, 0.33f, Color.White);

        for (int i = 0; i < tracked.Count; i++)
        {
            Challenge c = tracked[i];
            float ry = y + 26f + i * 40f;
            double cur = Math.Min(stats[c.Cat], c.Target);

            Rect(x, ry, w, 38f, Color.FromArgb(140, 10, 10, 10));
            Text(c.Name, x + 8f, ry + 2f, 0.3f, Color.White);
            Text(Fmt(c.Cat, cur) + " / " + Fmt(c.Cat, c.Target), x + 8f, ry + 17f, 0.26f, Color.LightGray);
            Rect(x + 8f, ry + 33f, w - 16f, 3f, Color.FromArgb(110, 255, 255, 255));
            Rect(x + 8f, ry + 33f, (w - 16f) * (float)(cur / c.Target), 3f, DiffColor(c.Difficulty));
        }
    }

    // ------------------------------------------------------------------ save / load
    void Save()
    {
        try
        {
            string l1 = string.Join(",", stats.Select(s => s.ToString("R", CultureInfo.InvariantCulture)).ToArray());
            string l2 = string.Join(",", challenges.Where(c => c.Done).Select(c => c.Id.ToString()).ToArray());
            string l3 = bonusPaid ? "1" : "0";
            File.WriteAllLines(savePath, new[] { l1, l2, l3 });
        }
        catch { }
    }

    void Load()
    {
        try
        {
            if (!File.Exists(savePath)) return;
            string[] lines = File.ReadAllLines(savePath);
            if (lines.Length < 3) return;

            string[] s = lines[0].Split(',');
            for (int i = 0; i < Math.Min(s.Length, CATS); i++)
                double.TryParse(s[i], NumberStyles.Float, CultureInfo.InvariantCulture, out stats[i]);

            if (lines[1].Length > 0)
            {
                HashSet<int> ids = new HashSet<int>(lines[1].Split(',').Select(x => { int v; return int.TryParse(x, out v) ? v : -1; }));
                foreach (Challenge c in challenges) c.Done = ids.Contains(c.Id);
            }
            bonusPaid = lines[2].Trim() == "1";
        }
        catch { }
    }
}
