using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Shouldly;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FluentCMS.Admin.EndToEnd;

// The main path of the content type builder (ADR 0017): a type is made with a field of each type the host has, an entry of it
// is written in the form every type has, a field is renamed, one is retired and deleted for good, and then the type goes with
// its entry, so that no other case finds it. The rest is in the component tests of the admin half.
public sealed class TypeBuilderTests(EndToEndHost host) : BrowserTest(host)
{
    private string Name => $"trip-{Mark}";

    [Fact]
    public async Task ATypeIsBuiltHoldsAnEntryAndIsChangedAndDeleted()
    {
        var browser = await OpenBrowserAsync();
        var tab = await SignedInTabAsync(browser, "types/new", await Host.CreateEditorAsync("Super Admin"));
        var page = tab.Page;
        await page.Locator("#new-display-name").FillAsync($"Trips {Mark}");
        await page.Locator("#new-name").FillAsync(Name);
        await Button(page, "Types.New.Next").ClickAsync();
        await Button(page, "Types.Fields.Start").ClickAsync();
        await AddAsync(page, "longText", "Summary");
        await AddAsync(page, "richText", "Story");
        await AddAsync(page, "email", "Contact");
        await AddAsync(page, "url", "Website");
        await AddAsync(page, "integer", "Seats");
        await AddAsync(page, "decimal", "Price");
        await AddAsync(page, "boolean", "Guided");
        await AddAsync(page, "date", "Starts");
        await AddAsync(page, "dateTime", "Closes");
        await AddAsync(page, "select", "Region", async drawer =>
        {
            foreach (var option in (string[])["Europe", "Asia"])
            {
                await drawer.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Text("Types.Field.OptionAdd"), Exact = true }).ClickAsync();
                var added = drawer.Locator("#field-options-list input").Last;
                await Expect(added).ToHaveValueAsync("");
                await added.FillAsync(option);
            }
        });
        await AddAsync(page, "relation", "Tag", drawer => drawer.Locator("#field-target").SelectOptionAsync("tag"));
        await AddAsync(page, "media", "Cover");
        await AddAsync(page, "component", "Search result", drawer => drawer.Locator("#field-component").SelectOptionAsync("seo"));
        await AddAsync(page, "blocks", "Sections", drawer => drawer.Locator("#field-blocks").GetByRole(AriaRole.Checkbox).First.CheckAsync());
        await AddAsync(page, "json", "Data");

        await Button(page, "Types.Type.ReviewCreate").ClickAsync();
        await SaveAsync(tab, "POST", "/types", Text("Types.Save.Create"), 201);
        await Expect(page).ToHaveURLAsync(new Regex($"/admin/types/{Name}$"));
        await Expect(page.Locator("main h1")).ToHaveTextAsync($"Trips {Mark}");

        // The menu has the type at once, and core's own form edits an entry of it.
        await page.Locator("#admin-nav").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = $"Trips {Mark}", Exact = true }).ClickAsync();
        await page.Locator("main").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.List.New"), Exact = true }).First.ClickAsync();
        await page.Locator("#field-title").FillAsync("Fjords");
        await page.Locator("#field-seats").FillAsync("12");
        await page.Locator("#field-region").SelectOptionAsync("Asia");
        var created = await tab.AnswerAsync(
            () => page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.EditorText("Content.Form.Save"), Exact = true }).ClickAsync(),
            response => response.Request.Method == "POST" && Path(response).EndsWith($"/content/{Name}", StringComparison.Ordinal));
        var entry = await Ui.CreatedIdAsync(created, $"content/{Name}");
        await Expect(page.Locator("main h1")).ToHaveTextAsync("Fjords");

        // The same name in another kind is another page, which is asked before.
        await page.GotoAsync(new Uri(Host.Admin, $"types/{Name}").AbsoluteUri);

        // The form of a field has an address, which Back leaves and Forward and a reload lead to. Closing it takes the address away.
        await Row(page, "Seats").ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex($"/types/{Name}\\?field=seats$"));
        await page.GoBackAsync();
        await Expect(page.Locator("#field-label")).ToBeHiddenAsync();
        await Expect(page).ToHaveURLAsync(new Regex($"/types/{Name}$"));
        await page.GoForwardAsync();
        await Expect(page.Locator("#field-label")).ToHaveValueAsync("Seats");
        await page.ReloadAsync();
        await Expect(page.Locator("#field-label")).ToHaveValueAsync("Seats");
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator("#field-label")).ToBeHiddenAsync();
        await Expect(page).ToHaveURLAsync(new Regex($"/types/{Name}$"));

        // Back leaves a form with something typed in it as it is.
        await Row(page, "Price").ClickAsync();
        await page.Locator("#field-label").FillAsync("Fare");
        await page.GoBackAsync();
        await Expect(page).ToHaveURLAsync(new Regex($"/types/{Name}$"));
        await Expect(page.Locator("#field-label")).ToHaveValueAsync("Fare");
        await CancelAsync(page);

        // Escape closes the form of a field only while nothing is typed in it, in whichever input.
        await EscapeClosesAsync(page, "Seats");
        foreach (var (part, input, typed) in ((string, string, string)[])[("Types.Field.General", "#field-help", "How many"), ("Types.Field.Rules", "#field-minimum", "-5"), ("Types.Field.General", "#field-label", "Chairs")])
        {
            await Row(page, "Seats").ClickAsync();
            await Drawer(page).GetByRole(AriaRole.Tab, new LocatorGetByRoleOptions { Name = Text(part) }).ClickAsync();
            await page.Locator(input).ClearAsync();
            await page.Locator(input).PressSequentiallyAsync(typed);
            await page.Keyboard.PressAsync("Escape");
            await Expect(page.Locator(input)).ToBeVisibleAsync();
            await Expect(page.Locator(input)).ToHaveValueAsync(typed);
            await CancelAsync(page);
            await EscapeClosesAsync(page, "Seats");
        }

        // A text the browser cannot read as a number has no value, and counts as typed all the same.
        await Row(page, "Price").ClickAsync();
        await Drawer(page).GetByRole(AriaRole.Tab, new LocatorGetByRoleOptions { Name = Text("Types.Field.Rules") }).ClickAsync();
        await page.Locator("#field-minimum").PressSequentiallyAsync("-");
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator("#field-minimum")).ToBeVisibleAsync();
        (await page.Locator("#field-minimum").EvaluateAsync<bool>("input => input.validity.badInput")).ShouldBeTrue();
        await page.Keyboard.PressAsync("Backspace");
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator("#field-label")).ToBeHiddenAsync();

        // The day alone is no date, which Done says at the input until the rest is there.
        foreach (var (label, message, whole) in ((string, string, string)[])[("Starts", "Types.Field.DateUnreadable", "2026-05-17"), ("Closes", "Types.Field.DateTimeUnreadable", "2026-05-17T10:30")])
        {
            await Row(page, label).ClickAsync();
            await Drawer(page).GetByRole(AriaRole.Tab, new LocatorGetByRoleOptions { Name = Text("Types.Field.Rules") }).ClickAsync();
            var date = page.Locator("#field-default");

            // WebKit on Windows has no date input and makes it one for text, where a part of a date is a text like any other.
            if (await date.EvaluateAsync<bool>("input => input.type !== 'text'"))
            {
                await date.PressSequentiallyAsync("12");
                await page.Keyboard.PressAsync("Escape");
                await Expect(date).ToBeVisibleAsync();
                await Drawer(page).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Text("Types.Field.Done"), Exact = true }).ClickAsync();
                await Expect(Drawer(page)).ToContainTextAsync(Text(message));
                await Expect(date).ToHaveAttributeAsync("aria-invalid", "true");
                (await date.EvaluateAsync<bool>("input => input.validity.badInput")).ShouldBeTrue();
                await date.FillAsync(whole);
                await Expect(Drawer(page)).Not.ToContainTextAsync(Text(message));
            }

            await CancelAsync(page);
        }

        // The digits of a number stay under the cursor, and a text that is no number for the input is not taken as one.
        await Row(page, "Price").ClickAsync();
        await Drawer(page).GetByRole(AriaRole.Tab, new LocatorGetByRoleOptions { Name = Text("Types.Field.Rules") }).ClickAsync();
        var minimum = page.Locator("#field-minimum");
        await minimum.PressSequentiallyAsync("1.05");
        foreach (var (key, shown) in ((string, string)[])[("Backspace", "1.0"), ("7", "1.07"), ("Backspace", "1.0"), ("0", "1.00"), ("3", "1.003"), ("Home", "1.003"), ("2", "21.003")])
        {
            await page.Keyboard.PressAsync(key);
            await Expect(minimum).ToHaveValueAsync(shown);
        }

        // What the browser cannot read has no value to ask the input for, so the message is the sign that Done took nothing.
        // WebKit leaves a sign after a digit out of the input.
        foreach (var typed in Host.Engine == BrowserEngine.WebKit ? ["5e"] : (string[])["5e", "5-"])
        {
            await minimum.ClearAsync();
            await minimum.PressSequentiallyAsync(typed);
            await Drawer(page).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Text("Types.Field.Done"), Exact = true }).ClickAsync();
            await Expect(Drawer(page)).ToContainTextAsync(Text("Types.Field.Unreadable"));
            (await minimum.EvaluateAsync<bool>("input => input.validity.badInput")).ShouldBeTrue();
            await page.Keyboard.PressAsync("Backspace");
            await Expect(minimum).ToHaveValueAsync("5");
            await Expect(Drawer(page)).Not.ToContainTextAsync(Text("Types.Field.Unreadable"));
        }

        foreach (var typed in (string[])["1e3", "0.12345678901234567890123456789012"])
        {
            await minimum.ClearAsync();
            await minimum.PressSequentiallyAsync(typed);
            await Drawer(page).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Text("Types.Field.Done"), Exact = true }).ClickAsync();
            await Expect(Drawer(page)).ToContainTextAsync(Ui.Format(Text("Types.Field.NotNumber"), typed));
            await Expect(minimum).ToHaveValueAsync(typed);
        }

        await CancelAsync(page);

        // A choice counts as soon as it is made, without a move of the focus or a wait.
        await Row(page, "Seats").ClickAsync();
        await Drawer(page).GetByRole(AriaRole.Tab, new LocatorGetByRoleOptions { Name = Text("Types.Field.Form") }).ClickAsync();
        await page.Locator("#field-width").SelectOptionAsync(new SelectOptionValue { Index = 1 });
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator("#field-width")).ToBeVisibleAsync();
        await CancelAsync(page);
        await Row(page, "Seats").ClickAsync();
        await page.Locator("#field-label").FillAsync("Chairs");

        await Drawer(page).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Text("Types.Field.Done"), Exact = true }).ClickAsync();
        await OtherKindAsync(page);
        await ConfirmAsync(page.Locator("#types-leave-dialog"), "Types.Leave.Stay");
        await Expect(Row(page, "Chairs")).ToBeVisibleAsync();
        await OtherKindAsync(page);
        await page.Locator("#types-leave-dialog").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Text("Types.Leave.Leave"), Exact = true }).ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync(Ui.Format(Text("Types.Type.Missing"), Name));

        await page.GotoAsync(new Uri(Host.Admin, $"types/{Name}").AbsoluteUri);
        await Row(page, "Seats").ClickAsync();
        await page.Locator("#field-label").FillAsync("Places");
        await page.Locator("#field-name").FillAsync("places");
        await Drawer(page).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Text("Types.Field.Done"), Exact = true }).ClickAsync();
        await Button(page, "Types.Type.Review").ClickAsync();
        await Expect(page.Locator("#plan")).ToContainTextAsync("places");
        await SaveAsync(tab, "PATCH", $"/types/{Name}", Ui.Format(Text("Types.Save.SaveOne"), "1"), 200);

        // The form of the field stays under the question, which is answered over it.
        await Row(page, "Region").ClickAsync();
        await Drawer(page).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Text("Types.Retire.FieldAction"), Exact = true }).ClickAsync();
        await ConfirmAsync(page.Locator("#retire"), "Types.Retire.FieldConfirm");
        await Expect(Row(page, "Region")).ToHaveCountAsync(0);

        await page.GotoAsync(new Uri(Host.Admin, $"types/{Name}?part=retired").AbsoluteUri);
        await page.Locator("main table").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Text("Types.Delete.Action") }).ClickAsync();
        await ConfirmAsync(page.Locator("#delete-type"), "Types.Delete.Confirm");
        await Expect(page.Locator("main table")).ToContainTextAsync(DeletedOrWaiting);

        // The value is under the new name, and the retired field is out of the form.
        await page.GotoAsync(new Uri(Host.Admin, $"content/{Name}/{entry:D}").AbsoluteUri);
        await Expect(page.Locator("#field-places")).ToHaveValueAsync("12");
        await Expect(page.Locator("#field-region")).ToHaveCountAsync(0);

        // A file with one more field adds it, and what the file leaves out stays.
        await page.GotoAsync(new Uri(Host.Admin, "types/import").AbsoluteUri);
        var file = $$"""{ "collections": [{ "name": "{{Name}}", "displayName": "Trips {{Mark}}", "fields": [{ "name": "notes", "type": "text", "display": { "label": "Notes" } }] }] }""";
        await page.Locator("main input[type=file]").SetInputFilesAsync(new FilePayload { Name = "types.json", MimeType = "application/json", Buffer = Encoding.UTF8.GetBytes(file) });
        var imported = await tab.AnswerAsync(
            () => page.Locator("main").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Ui.Format(Text("Types.Import.ImportOne"), "1"), Exact = true }).ClickAsync(),
            response => response.Request.Method == "POST" && Path(response).EndsWith("/types/import", StringComparison.Ordinal));
        imported.Status.ShouldBe(200);
        await Expect(page.Locator("main h1")).ToHaveTextAsync(Text("Types.Import.Finished"));
        await page.Locator("main").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = $"Trips {Mark}", Exact = true }).ClickAsync();
        await Expect(Row(page, "Notes")).ToBeVisibleAsync();
        await Expect(Row(page, "Places")).ToBeVisibleAsync();

        await page.GotoAsync(new Uri(Host.Admin, $"types/{Name}").AbsoluteUri);
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = Ui.Format(Text("Types.Type.More"), $"Trips {Mark}"), Exact = true }).ClickAsync();
        await MenuItem(page, "Types.Retire.TypeAction").ClickAsync();
        await ConfirmAsync(page.Locator("#retire"), "Types.Retire.TypeConfirm");
        await page.GotoAsync(new Uri(Host.Admin, $"types/{Name}").AbsoluteUri);
        await Button(page, "Types.Delete.Action").ClickAsync();
        await page.Locator("#delete-type-name").FillAsync(Name);
        await ConfirmAsync(page.Locator("#delete-type"), "Types.Delete.Confirm");
        await Expect(page.Locator("main")).ToContainTextAsync(DeletedOrWaiting);
        browser.PolicyViolations.ShouldBeEmpty();
    }

    // Each way to close the form of a field takes its entry out of the history, so that one Back leaves the type, also where
    // the page was loaded with the form open. Without the Navigation API the page cannot tell what is before such an entry.
    [Fact]
    public async Task OneBackLeavesATypeWhoseFormsWereClosed()
    {
        var token = TestContext.Current.CancellationToken;
        using var api = await Host.ManagementClientAsync();
        await RuntimeTypes.MakeAsync(api, Name, token);
        try
        {
            var browser = await OpenBrowserAsync();
            var page = (await SignedInTabAsync(browser, "types", await Host.CreateEditorAsync("Super Admin"))).Page;
            string[] reloads = await page.EvaluateAsync<bool>("() => 'navigation' in window") ? ["", "before", "open"] : ["", "before"];
            foreach (var reload in reloads)
            {
                await page.Locator($"#type-collection-{Name}").ClickAsync();
                await Expect(page).ToHaveURLAsync(new Regex($"/types/{Name}$"));
                if (reload == "before")
                {
                    await page.ReloadAsync();
                }

                await EscapeClosesAsync(page, "Title");
                await Expect(page).ToHaveURLAsync(new Regex($"/types/{Name}$"));
                await Row(page, "Title").ClickAsync();
                await Expect(page).ToHaveURLAsync(new Regex($"/types/{Name}\\?field=title$"));
                await Expect(page.Locator("#field-label")).ToBeVisibleAsync();
                if (reload == "open")
                {
                    await page.ReloadAsync();
                    await Expect(page.Locator("#field-label")).ToBeVisibleAsync();
                }

                await CancelAsync(page);
                await Expect(page).ToHaveURLAsync(new Regex($"/types/{Name}$"));

                await page.GoBackAsync();
                await Expect(page).ToHaveURLAsync(new Regex("/admin/types$"));
            }
        }
        finally
        {
            await RuntimeTypes.DeleteAsync(api, Name, CancellationToken.None);
        }
    }

    // The job of a deletion starts within a minute, so either may show.
    private static Regex DeletedOrWaiting => new($"{Regex.Escape(Text("Types.Deleting.WaitingBadge"))}|{Regex.Escape(Text("Types.Deleting.Badge"))}");

    private async Task OtherKindAsync(IPage page)
    {
        await page.EvaluateAsync("address => Blazor.navigateTo(address)", $"types/{Name}?kind=component");
        await Expect(page.Locator("#types-leave-dialog")).ToBeVisibleAsync();
    }

    private static async Task EscapeClosesAsync(IPage page, string label)
    {
        await Row(page, label).ClickAsync();
        await Expect(page.Locator("#field-label")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator("#field-label")).ToBeHiddenAsync();
    }

    private static async Task CancelAsync(IPage page)
    {
        await Drawer(page).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Text("Types.Dialog.Cancel"), Exact = true }).ClickAsync();
        await Expect(page.Locator("#field-label")).ToBeHiddenAsync();
    }

    private static string Text(string key) => Repository.Text("plugins/FluentCMS.Plugins.ContentTypes.Admin/ContentTypesResources.resx", key);

    private static string Path(IResponse response) => new Uri(response.Url).AbsolutePath;

    private static ILocator Button(IPage page, string key) =>
        page.Locator(".fl-app-shell__main").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Text(key), Exact = true }).First;

    private static ILocator Drawer(IPage page) => page.Locator("#field-drawer");

    private static ILocator Row(IPage page, string label) =>
        page.Locator("main").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { NameRegex = new Regex($"^{label} ?,") });

    private static ILocator MenuItem(IPage page, string key) =>
        page.GetByRole(AriaRole.Menuitem, new PageGetByRoleOptions { Name = Text(key), Exact = true }).Filter(new LocatorFilterOptions { Visible = true });

    // The dialog closes once the server has answered, so the page is left only then.
    private static async Task ConfirmAsync(ILocator dialog, string key)
    {
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Text(key), Exact = true }).ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();
    }

    private static async Task AddAsync(IPage page, string type, string label, Func<ILocator, Task>? fill = null)
    {
        await Button(page, "Types.Fields.Add").ClickAsync();
        await page.Locator("#add-field").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = $"{Text($"Types.FieldType.{type}")} {Text($"Types.Palette.{type}")}" }).ClickAsync();
        await page.Locator("#field-label").FillAsync(label);
        if (fill is not null)
        {
            await fill(Drawer(page));
        }

        await Drawer(page).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Text("Types.Field.Add"), Exact = true }).ClickAsync();
        await Expect(Row(page, label)).ToBeVisibleAsync();
    }

    private static async Task SaveAsync(AdminTab tab, string method, string path, string button, int status)
    {
        var answer = await tab.AnswerAsync(
            () => tab.Page.Locator("#plan").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = button, Exact = true }).ClickAsync(),
            response => response.Request.Method == method && Path(response).EndsWith(path, StringComparison.Ordinal));
        answer.Status.ShouldBe(status);
        await Expect(tab.Page.Locator("#plan")).ToBeHiddenAsync();
    }
}
