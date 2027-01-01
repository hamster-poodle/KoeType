using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using KoeType.Desktop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

// This process owns the editor. The parent can reset the fixture, switch focus
// or read DOM state; it never supplies script or writes the transcription.
internal static class WebTarget
{
    [DllImport("user32.dll")] static extern IntPtr GetFocus();
    [DllImport("user32.dll")] static extern void NotifyWinEvent(uint evt, IntPtr hwnd, int obj, int child);

    private const string Page = """
        <!doctype html><html lang="ja"><meta charset="utf-8">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'">
        <style>textarea,div{display:block;width:90%;height:64px;margin:18px;border:1px solid #555;font:22px sans-serif}</style>
        <textarea id="plain" aria-label="textarea" spellcheck="false"></textarea>
        <div id="rich" contenteditable="true" role="textbox" aria-label="contenteditable" spellcheck="false"></div>
        <input id="secret" type="password" autocomplete="off">
        <script>
        const fields = [document.querySelector('textarea'), document.querySelector('div')];
        let field, other, enters, arrows, appearances, duplicate, refuse, pastes, changes, keys, visitedOther, stray;
        document.addEventListener('focusin', e => { if (e.target === other) visitedOther = true; });
        document.addEventListener("paste", e => {
           pastes++;
           if (e.target !== field) stray = true;
           if (refuse && e.target === field) e.preventDefault();
        });
        const text = el => el.tagName === 'TEXTAREA' ? el.value : el.innerText;
        function focusAt(el, offset) {
          el.focus();
          if (el.tagName === 'TEXTAREA') el.setSelectionRange(offset, offset);
          else getSelection().collapse(el.firstChild || el, offset);
        }
        function prepare(selected) {
          const value = selected ? '前😀旧後' : '';
          if (field === fields[0]) field.value = value;
          else field.textContent = value;
          focusAt(field, selected ? 3 : 0);
          if (selected) {
            if (field === fields[0]) field.setSelectionRange(3,4);
            else getSelection().extend(field.firstChild,4);
          }
        }
        function reset(index) {
          field = fields[index]; other = fields[1-index];
          fields[0].value = fields[1].textContent = '前後';
          enters = arrows = appearances = pastes = changes = keys = 0; duplicate = refuse = false;
          visitedOther = stray = false;
          window.moveOnInput = false;
          focusAt(field, 1);
        }
        function replaceField() {
          // Same HWND, DOM id, contents and caret, but a different editor.
          const clone = field.cloneNode(true);
          field.replaceWith(clone);
          fields[fields.indexOf(field)] = clone;
          field = clone;
          focusAt(field, 1);
        }
        function change(value) {
          if (field === fields[0]) field.value = value;
          else field.textContent = value;
          focusAt(field, value.length - 1);
        }
        document.addEventListener('keydown', e => {
          keys++;
          if (e.key === 'Enter') enters++;
          if (e.key.startsWith('Arrow')) arrows++;
        }, true);
        document.addEventListener('input', e => {
          if (e.target !== field) { stray = true; return; }
          changes++;
          if (window.moveOnInput) { window.moveOnInput = false; focusAt(other, 1); }
          const value = text(field);
          const matches = value.match(/橋と橋。|3から始まる。/g);
          if (matches && !value.includes('続')) appearances++;
          if (matches?.length > 1) duplicate = true;
        }, true);
        function state() {
          return {Active: document.hasFocus() ? document.activeElement.id : '',
                  Value: text(field), Other: text(other), Enters: enters, Arrows: arrows,
                  Selected: field === fields[0] ? field.selectionEnd - field.selectionStart : getSelection().toString().length,
                  Appearances: appearances, Duplicate: duplicate, Pastes: pastes, Changes: changes, Keys: keys,
                  VisitedOther: visitedOther, Stray: stray};
        }
        </script></html>
        """;

    internal static int Run(string profile)
    {
        using var form = new Form { Text = "KoeType WebInputTests", Width = 620, Height = 310 };
        using var view = new WebView2 { Dock = DockStyle.Fill };
        using var reference = new Form { Text = "KoeType reference", Width = 320, Height = 140 };
        using var notes = new TextBox { Text = "資料", Dock = DockStyle.Top };
        reference.Controls.Add(notes);
        form.Controls.Add(view);
        int result = 1;
        form.Shown += async (_, _) =>
        {
            try
            {
                var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profile);
                await view.EnsureCoreWebView2Async(environment);
                var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                view.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
                view.CoreWebView2.NewWindowRequested += (_, e) => e.Handled = true;
                view.NavigateToString(Page);
                if (!await loaded.Task) throw new IOException("Local fixture navigation failed");
                form.Activate();
                NativeMethods.SetForegroundWindow(form.Handle);
                view.Focus();
                Console.WriteLine(form.Handle.ToInt64());
                using var input = new StreamReader(Console.OpenStandardInput());
                // Never wait for the parent's next command on the WebView2 UI thread.
                while (await Task.Run(input.ReadLine) is { } command)
                {
                    if (command == "quit") { result = 0; break; }
                    if (command == "reference")
                    {
                        reference.Show();
                        reference.Activate();
                        notes.Focus();
                        if (NativeMethods.GetForegroundWindow() != reference.Handle || !notes.Focused)
                            throw new Exception("Reference window did not receive focus");
                    }
                    if (notes.Text != "資料") throw new Exception("Input reached the reference window");
                    if (command == "announce")
                    {
                        // A focus notification can arrive after the editor already has focus.
                        NotifyWinEvent(0x8005, GetFocus(), -4, 0);
                    }
                    string script = command switch
                    {
                        "plain" => "reset(0); state()",
                        "rich" => "reset(1); state()",
                        "readonly" => "fields[0].readOnly=true; state()",
                        "writable" => "fields[0].readOnly=false; state()",
                        "password" => "document.getElementById('secret').focus(); state()",
                        "empty" => "prepare(false); state()",
                        "selected" => "prepare(true); state()",
                        "end" => "focusAt(field, 2); state()",
                        "changed" => "change('前橋と箸。後'); state()",
                        "changed-before-input" => "change('別後'); state()",
                        "replaced" => "replaceField(); state()",
                        "moved" => "focusAt(field, 1); state()",
                        "auto" => "window.moveOnInput=true; state()",
                        "refuse" => "refuse = true; state()",
                        "switch" => "focusAt(other, 1); state()",
                        "quick-switch" => "setTimeout(() => focusAt(other, 1), 150); state()",
                        "busy-switch" => "setTimeout(() => focusAt(other, 1), 300); state()",
                        "busy-replaced" => "setTimeout(replaceField, 300); state()",
                        "busy-switch-back" => "setTimeout(() => focusAt(other, 1), 300); setTimeout(() => focusAt(field, 1), 600); state()",
                        "read" or "busy" or "unavailable" or "reference" or "announce" => "state()",
                        _ => throw new InvalidDataException(command)
                    };
                    Console.WriteLine(await view.ExecuteScriptAsync(script));
                    // The renderer can still change focus while the host cannot answer UI Automation.
                    if (command == "quick-switch") System.Threading.Thread.Sleep(450);
                    if (command is "busy" or "busy-switch" or "busy-switch-back" or "busy-replaced") System.Threading.Thread.Sleep(950);
                    if (command == "unavailable") System.Threading.Thread.Sleep(2200);
                }
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { if (!form.IsDisposed) form.Close(); }
        };
        Application.Run(form);
        return result;
    }
}
