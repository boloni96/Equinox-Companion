using System.Numerics;
using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private static void DrawHelperStatusText(string text,bool stale=false,bool stopped=false,string? status=null,bool notice=false)
    {
        var tone=HelperStatusPolicy.Tone(status??text,stale,stopped,notice);
        var color=tone switch {
            "working"=>new Vector4(.35f,.88f,.5f,1),
            "waiting"=>new Vector4(1,.84f,.3f,1),
            "blocked"=>new Vector4(1,.58f,.25f,1),
            "error"=>new Vector4(1,.35f,.35f,1),
            _=>new Vector4(.67f,.70f,.75f,1)
        };
        ImGui.PushStyleColor(ImGuiCol.Text,color);ImGui.TextWrapped(text);ImGui.PopStyleColor();
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Green: working • Yellow: waiting/paused • Orange: blocked • Red: error • Grey: stopped/status unavailable");
    }
    private string helperStopConfirm="";
    private void DrawHelperPanel()
    {
        if(ImGui.Button("Open Helper / FollowThem"))companionHelperWindow.IsOpen=true;
        SameLineIfFits(32);
        WorkshopInfoHint("Open FollowThem, quest assistance and the quest library in their own window.");
        ImGui.TextDisabled("/eqhelper · /eqfollow · /eqquests");
    }
    private void DrawHelperWindowBody()
    {
        if(ImGui.BeginTabBar("helper-sections")){
            if(ImGui.BeginTabItem("FollowThem")){if(ImGui.BeginChild("FollowThemBody",Vector2.Zero,false))DrawFollowThem();ImGui.EndChild();ImGui.EndTabItem();}
            if(ImGui.BeginTabItem("Quest Helper")){
                ImGui.BeginChild("QuestHelperBody",Vector2.Zero,false);
                if(ImGui.Button("Quest library"))OpenQuestLibrary();
                SameLineIfFits(32);
                WorkshopInfoHint("Browse class and job quests, the Navigator and the map.");
                ImGui.Separator();
                MessageToggle("Share my NPC and dialogue actions with active followers",config.FollowThem.ShareQuestActions,v=>config.FollowThem.ShareQuestActions=v);
                SameLineIfFits(32);
                WorkshopInfoHint("Share quest conversations during an active session. Ordinary vendor dialogue and NPC chatter are ignored. Event purchases require the Follower will buy the same button. Both players need Journal V7.11.87 on Cloudflare and the same pairing key.");
                MessageToggle("Enable Quest Helper for my next follow session",config.FollowThem.QuestHelper,v=>config.FollowThem.QuestHelper=v);
                if(ImGui.IsItemHovered())ImGui.SetTooltip("Only the follower grants permission when pressing Start. Stop revokes it. Only the leader can pause/resume. Follower Stop ends permission; the leader cannot restart it.");
                SameLineIfFits(32);
                WorkshopInfoHint("Assistance starts disabled. Both players need matching NPCs, response text and quest progress. Quest acceptance, completion and FATE Level Sync follow the leader. Choose optional rewards and answer general Yes/No prompts manually. Journal V7.11.91 adds Ironworks hand token exchanges and matching solo quest battle prompts. Lifestream supports approaching from the right. Combat and obstacle navigation stay manual.");
                MessageToggle("Mirror the leader's cutscene skips (next session)",config.FollowThem.VerifiedCutsceneSkip,v=>config.FollowThem.VerifiedCutsceneSkip=v);
                SameLineIfFits(32);
                WorkshopInfoHint("Cutscene skipping is optional. Changes apply after Stop and Start. Matched dialogue advances without replaying the leader’s reading pauses.");
                MessageToggle("Use TextAdvance instead of Companion (optional; next session)",config.FollowThem.UseTextAdvanceCutsceneSkip,v=>config.FollowThem.UseTextAdvanceCutsceneSkip=v);
                SameLineIfFits(32);
                WorkshopInfoHint(config.FollowThem.UseTextAdvanceCutsceneSkip
                    ?"Companion requests matching skips and then releases control of TextAdvance."
                    :"Built-in skipping needs no extra plugin. Companion presses Escape once for the matched scene and selects Yes only in the verified skip menu. It stops on a mismatch or timeout.");
                ImGui.TextWrapped(config.FollowThem.UseTextAdvanceCutsceneSkip
                    ?"Install and load TextAdvance. Stop other plugins controlling it first."
                    :"Built-in cutscene skipping still needs in-game validation.");
                if(ImGui.CollapsingHeader("Install optional TextAdvance")){
                    ImGui.TextWrapped("On the follower: /xlsettings > Experimental > Custom Plugin Repositories. Add the repository below and Save. If you already use the NightmareXIV repository for Lifestream, skip this step.");
                    if(ImGui.Button("Copy TextAdvance repository URL"))ImGui.SetClipboardText("https://github.com/NightmareXIV/MyDalamudPlugins/raw/main/pluginmaster.json");
                    ImGui.SameLine();
                    if(ImGui.Button("Open TextAdvance installation guide"))Dalamud.Utility.Util.OpenLink("https://github.com/NightmareXIV/TextAdvance#installation");
                    ImGui.TextWrapped("Open /xlplugins, search TextAdvance, and install/load it. Global automation can stay off. Select Use TextAdvance instead of Companion above, then Stop/Start the follower session. Companion built-in mode does not require TextAdvance.");
                }
                if(followSession.Armed){ImGui.TextWrapped(helperPermission.Quest?"Quest assistance permitted for this session.":"This session allows FollowThem only.");DrawHelperFollowerControls();}
                if(helperBlocked.Length>0)DrawHelperStatusText("Blocked: "+helperBlocked);
                if(ImGui.Button("Open Helper Controls"))helperWindowOpen=true;
                if(ImGui.CollapsingHeader("About Quest Helper")){
                    ImGui.TextWrapped("Thanks to TextAdvance/ECommons and YesAlready for their public dialogue and cutscene research, and FFXIVClientStructs for the game interfaces. Equinox adds session controls and matching leader actions.");
                    if(ImGui.SmallButton("TextAdvance"))Dalamud.Utility.Util.OpenLink("https://github.com/NightmareXIV/TextAdvance");ImGui.SameLine();if(ImGui.SmallButton("YesAlready"))Dalamud.Utility.Util.OpenLink("https://github.com/PunishXIV/YesAlready");
                }
                ImGui.EndChild();ImGui.EndTabItem();
            }
            if(ImGui.BeginTabItem("Events",selectHelperEvents?ImGuiTabItemFlags.SetSelected:ImGuiTabItemFlags.None)){
                DrawQuestEvents();ImGui.EndTabItem();
            }
            selectHelperEvents=false;
            if(ImGui.BeginTabItem("Quests & recorder")){DrawQuestTools(includeEvents:false);ImGui.EndTabItem();}
            ImGui.EndTabBar();
        }
    }
    private void DrawHelperFollowerControls()
    {
        if(!followSession.Armed)return;
        if(helperLastIssue.Length>0)DrawHelperStatusText("Quest Helper blocked: "+helperLastIssue);
        if(helperPermission.QuestPaused)DrawHelperStatusText("Quest Helper paused by the leader; FollowThem remains available.");
        if(helperPermission.LeaderPaused)DrawHelperStatusText("Paused by the leader. You can stop the session at any time.");
        if(helperBlocked.Length>0&&ImGui.Button("Clear blocked dialogue and wait for a new NPC click")){ClearHelperActions();ResumeAfterConfirmedTravel();nextHelperStatus=default;}
    }
    private void DrawHelperControls()
    {
        if(!helperWindowOpen||!config.EnableFollowThem)return;
        ImGui.SetNextWindowSizeConstraints(new(320,195),new(float.MaxValue));
        ImGui.SetNextWindowSize(new Vector2(450,300),ImGuiCond.FirstUseEver);
        // Native ImGui window settings preserve position and collapsed state.
        if(ImGui.Begin("Helper Controls###EquinoxHelperControls",ref helperWindowOpen,SizeLockFlag) && !PauseWindowDraw("Helper Controls")){
            if(followSession.Armed){DrawHelperStatusText(config.FollowThem.TargetName+" — "+(HelperPaused?"Paused by leader":HelperQuestBusy?helperQuestStatus:followStatus));DrawHelperFollowerControls();if(ImGui.Button("Stop my session"))StopFollowThem();ImGui.Separator();}
            if(helperFollowers.Length==0)DrawHelperStatusText("No active followers. A follower starts the session from their own Companion.",stopped:true);
            foreach(var f in helperFollowers){
                ImGui.PushID(f.Id);
                var fresh=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()-f.Updated<15000;
                var status=!fresh?"Status unavailable":f.Control=="stop"?"Stopped":f.Control=="pause"?"Paused by leader":f.Status;
                DrawHelperStatusText(f.Name+" — "+status,!fresh,f.Control=="stop",status);
                if(f.QuestPaused)DrawHelperStatusText("Quest Helper paused; FollowThem remains active.");
                DrawHelperPurchaseButton(f);
                ImGui.TextDisabled(f.Quest?"FollowThem + Quest Helper":"FollowThem");
                ImGui.BeginDisabled(!fresh||f.Control=="stop"||helperControlTask!=null||helperControls.Count>0);
                if(ImGui.Button(f.Control=="pause"?"Resume FollowThem":"Pause FollowThem"))SendHelperControl(f,f.Control=="pause"?"resume":"pause");
                if(ImGui.IsItemHovered())ImGui.SetTooltip("Pause discards travel. Resume only resumes following; it does not replay trips made while paused.");
                if(ImGui.Button("Bring follower back"))RequestHelperBring(f);
                if(ImGui.IsItemHovered())ImGui.SetTooltip("Resume this active session and meet at your recent teleport destination, or a public aetheryte on your actual current map. The follower uses their own unlocked destinations and gil limit. Maps without a public teleport require another route. Requires Journal V7.11.86.");
                if(f.Quest){if(ImGui.Button(f.QuestPaused?"Resume Quest Helper":"Pause Quest Helper"))SendHelperControl(f,f.QuestPaused?"questResume":"questPause");if(ImGui.IsItemHovered())ImGui.SetTooltip("Pauses NPC, dialogue and FATE Level Sync assistance. FollowThem and travel continue. Resume with a fresh NPC interaction.");}
                ImGui.SameLine();if(ImGui.Button("Stop…"))helperStopConfirm=f.Id;
                ImGui.EndDisabled();
                if(helperStopConfirm==f.Id){ImGui.TextWrapped("End this session? The follower will need to press Start again.");if(ImGui.Button("Yes, end session")){SendHelperControl(f,"stop");helperStopConfirm="";}ImGui.SameLine();if(ImGui.Button("Keep session"))helperStopConfirm="";}
                ImGui.Separator();ImGui.PopID();
            }
            if(helperError.Length>0)DrawHelperStatusText(helperError,notice:true);
        }
        ImGui.End();
    }
}



