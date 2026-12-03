using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Hearthroom;

public partial class Shell {
    static async Task AnswerWorkspaceQuestion(Shell window, Task action, bool accept) {
        await WaitFor(() => window.activeShellDialog?.IsLoaded == true || action.IsCompleted, "workspace action requested confirmation");
        if (window.activeShellDialog == null) throw new Exception("workspace action ended before confirmation");
        if (accept) {
            var root = (FrameworkElement)VisualTreeHelper.GetChild(window.activeShellDialog, 0);
            InvokeSetting((Button)root.FindName("PrimaryButton"));
        } else window.activeShellDialog.Hide();
        await action;
    }

    async Task CheckWorkspaceActions() {
        fixtures = true;
        var original = workspace;
        var url = new Uri("https://hearthroom.club/workspace-test");
        var keep = await Open(url);
        var detached = await Open(url);
        var window = MoveToWindow([detached]);
        var remote = window.workspace;
        SelectTab(keep);
        var library = CreateWorkspace("资料库", "🌸", false);
        var folder = new TabFolder(); folder.Rename("收藏"); AddEntry(folder);
        var nested = new TabFolder(); nested.Rename("卡片"); AddEntry(nested, folder);
        var idle = await Open(url);
        var chat = await Open(new Uri("https://hearthroom.club/play/42"));
        MoveEntries([idle, chat], nested, 0);
        var cold = new BrowserTab { Address = url, Dormant = true, Owner = this };
        AddEntry(cold, folder);
        await WaitFor(() => chat.HasStage && idle.Core?.DocumentTitle == "书架", "chat and nested workspace fixture ready");
        await chat.Core.ExecuteScriptAsync("const draft=document.body.appendChild(document.createElement('textarea'));draft.id='draft';draft.value='手写草稿';document.querySelector('iframe').contentWindow.postMessage({ms:3,type:'generation',busy:true},'https://c42.hearthroom.club')");
        await WaitFor(() => chat.Busy, "generation active in workspace");
        await AnswerWorkspaceQuestion(window, window.UnloadWorkspace(library), false);
        if (current != chat || chat.Core.IsSuspended || !chat.Busy) throw new Exception("cancel suspended an active reply");
        await AnswerWorkspaceQuestion(window, window.UnloadWorkspace(library), true);
        await WaitFor(() => chat.Core.IsSuspended && idle.Core.IsSuspended && current == home, "all nested pages suspended from another window");
        if (cold.Core != null || detached.Core.IsSuspended || window.current != detached || chat.Parent != nested)
            throw new Exception("workspace unload affected an unrelated page or loaded a dormant tab");
        SelectTab(chat);
        await WaitFor(() => !chat.Core.IsSuspended && idle.Core.IsSuspended, "only the selected workspace tab resumes");
        if (await chat.Core.ExecuteScriptAsync("document.querySelector('#draft').value === '手写草稿'") != "true") throw new Exception("sleep lost the draft");
        await chat.Core.ExecuteScriptAsync("document.querySelector('iframe').contentWindow.postMessage({ms:3,type:'generation',busy:false},'https://c42.hearthroom.club')");
        await WaitFor(() => !chat.Busy, "resumed chat receives generation events");

        var loading = Open(url, background: true);
        var unload = UnloadWorkspace(library);
        await WaitFor(() => {
            if (activeShellDialog?.IsLoaded == true) throw new Exception("unexpected unload prompt: " + activeShellDialog.Content);
            return unload.IsCompleted;
        }, "unload while another tab initializes");
        await unload;
        await WaitFor(() => loading.IsCompleted, "background controller initialized");
        var late = await loading;
        await WaitFor(() => late.Core?.IsSuspended == true, "tab already loading at unload time suspended after navigation");
        SelectTab(late);
        MoveEntries([late], nested, 0);
        late.SetMuted(true);
        async Task DeclineNativeSuspension(bool release) {
            var pending = new TaskCompletionSource();
            late.Suspension = pending.Task;
            var request = UnloadWorkspace(library);
            pending.SetResult();
            await AnswerWorkspaceQuestion(this, request, release);
        }
        await DeclineNativeSuspension(false);
        if (late.Closed || !nested.Children.Contains(late)) throw new Exception("cancel discarded a page which declined native suspension");
        await DeclineNativeSuspension(true);
        var reload = (BrowserTab)nested.Children[0];
        if (!late.Closed || !reload.Dormant || reload.Core != null || !reload.Muted || reload.Address != url)
            throw new Exception("explicit release failed to preserve the reloadable tab");
        await UnloadWorkspace(remote);
        await WaitFor(() => window.current == null && detached.Core.IsSuspended, "active tab in detached window suspended");
        window.SelectTab(detached);
        await AnswerWorkspaceQuestion(window, window.DeleteWorkspace(library), false);
        if (workspace != library || cold.Closed || chat.Closed) throw new Exception("cancel deleted workspace contents");
        await AnswerWorkspaceQuestion(window, window.DeleteWorkspace(library), true);
        if (workspace != original || current != keep || window.current != detached || workspaces.Contains(library) ||
            !new[]{idle,chat,cold,reload}.All(t => t.Closed) || keep.Closed || !remote.Entries.Contains(detached))
            throw new Exception("active workspace deletion changed unrelated pages");
        var hidden = NewWorkspace("后台");
        var hiddenTab = new BrowserTab { Address = url, Dormant = true, Owner = this };
        hidden.Entries.Add(hiddenTab);
        await AnswerWorkspaceQuestion(this, DeleteWorkspace(hidden), true);
        if (!hiddenTab.Closed || current != keep) throw new Exception("hidden workspace removal changed the active tab");
        await AnswerWorkspaceQuestion(this, DeleteWorkspace(remote), true);
        await WaitFor(() => window.closing && detached.Closed && !keep.Closed && workspaces.Single() == original, "removed the deleted workspace's secondary window");
        await AnswerWorkspaceQuestion(this, DeleteWorkspace(original), true);
        var saved = Preferences.Read(dataFolder).Workspaces.Single();
        if (workspace == original || workspaces.Single() != workspace || !keep.Closed || !home.View.IsVisible ||
            current != home || saved.Id != workspace.Id || saved.Entries.Count != 0) throw new Exception("last workspace deletion did not preserve the pinned home");
        Log("PASS deleting active, inactive and last workspaces preserves unrelated windows and the pinned home");
        Log("COMPLETE"); Close();
    }
}
