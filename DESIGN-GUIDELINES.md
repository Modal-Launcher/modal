<!-- SPDX-License-Identifier: AGPL-3.0-only -->

# Design guidelines

[Brand](#brand) covers Modal's logo, colors, typeface and wording, and the rules for using them in articles, videos and
other designs. [Interface](#interface) covers how the launcher itself is put together.

## Brand

<p>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/brand/modal-logo-for-dark.svg">
    <img src="docs/assets/brand/modal-logo-for-light.svg" alt="Modal" height="72">
  </picture>
</p>

These guidelines are also at [modallauncher.com/brand](https://modallauncher.com/brand), where you can copy the colors
and download [all the logos in one ZIP](https://modallauncher.com/assets/brand/modal-brand.zip). If you change one copy,
change the other.

[Logo](#logo) · [Brand colors](#brand-colors) · [Typeface](#typeface) · [Corners](#corners) ·
[Name and wording](#name-and-wording) · [Screenshots](#screenshots) · [Permission](#permission)

### Logo

![The Modal icon with its construction lines](docs/assets/brand/guide-construction.svg)

| Part    | Measure | How it's drawn                                                                      |
| ------- | ------- | ----------------------------------------------------------------------------------- |
| Tile    | 100     | A square, 100 by 100 units. The other measurements use the same units.              |
| Corners | 24      | The corner radius. The curve starts gradually, so it isn't a plain quarter circle.  |
| Block   | 27      | The length of each edge. The block's center is 1 unit below the tile's center.      |
| Angle   | 30°     | The block is drawn in isometric view, so its sloping edges are 30° from horizontal. |

#### Which file to use

![The logo, the icon, the full name and the one-color icon, on dark and on white](docs/assets/brand/guide-versions.svg)

| File | When |
| ---- | ---- |
| Logo, [on dark](docs/assets/brand/modal-logo-for-dark.svg) or [on light](docs/assets/brand/modal-logo-for-light.svg) | The main logo. Use it when there's room for the name. |
| [Icon](docs/assets/brand/modal-icon.svg) | For avatars, app lists, small spaces and places where the name is already written. |
| With "Launcher", [on dark](docs/assets/brand/modal-launcher-logo-for-dark.svg) or [on light](docs/assets/brand/modal-launcher-logo-for-light.svg) | For places where people may not know Modal, such as a sponsor list or a video's end card. |
| One color: icon in [white](docs/assets/brand/modal-icon-white.svg) or [black](docs/assets/brand/modal-icon-black.svg), logo in [white](docs/assets/brand/modal-logo-white.svg) or [black](docs/assets/brand/modal-logo-black.svg) | For print and engraving, in solid white or solid black. |
| [Block](docs/assets/brand/modal-block.svg) without its tile | Only as decoration, with a full logo nearby. |

In the launcher, use `ModalLogo`, which draws the icon itself.

#### Room and size

![One block edge of clear space round the logo, and the icon from 16 to 96 pixels](docs/assets/brand/guide-room.svg)

- **Clear space: one block edge.** Leave at least this much space between the logo and any text, other logos or the edge
  of the picture. It's about a quarter of the icon's height.
- **Smallest size: 16 pixels.** That's the usual size of an icon in a browser tab. With the name next to it, the icon
  should be at least 20 pixels tall. In print, make it at least 5 mm.

#### What not to do with the logo

- Stretch, squash or tilt it.
- Recolor it. The only exceptions are the orange icon the launcher itself uses at Halloween and the red one at Christmas.
- Add a glow, a shadow or an outline.
- Set the name in another typeface.
- Put the logo with dark text on a dark background.

### Brand colors

![Night, Modal blue, off-white, gray, light blue, navy and deep blue](docs/assets/brand/guide-colors.svg)

Our backgrounds are mostly Night, with off-white text. Use Modal blue for links and the main button, and keep other text
and buttons off-white or gray.

| Color      | Hex       | RGB           | OKLCH                    | For                                    |
| ---------- | --------- | ------------- | ------------------------ | -------------------------------------- |
| Night      | `#080B0F` | 8, 11, 15     | `oklch(14.8% 0.010 255)` | Backgrounds                            |
| Modal blue | `#5CC8FF` | 92, 200, 255  | `oklch(79.1% 0.126 234)` | Buttons, links and highlights on Night |
| Off-white  | `#EAF1F7` | 234, 241, 247 | `oklch(95.5% 0.011 244)` | Text on Night                          |
| Gray       | `#94A2B0` | 148, 162, 176 | `oklch(70.6% 0.026 248)` | Smaller text on Night                  |
| Light blue | `#A5E4FF` | 165, 228, 255 | `oklch(88.6% 0.074 226)` | Blue text and hovered buttons          |
| Navy       | `#0C3550` | 12, 53, 80    | `oklch(31.6% 0.065 242)` | The block's dark side                  |
| Deep blue  | `#006FBF` | 0, 111, 191   | `oklch(53.3% 0.150 250)` | Links and buttons on white             |

The icon's tile has a gradient from `#A5E4FF` at the top left to `#2FA8EE` at the bottom right, with Modal blue just
past the middle. Please don't use the gradient outside the icon.

| Text       | On         | Contrast               |
| ---------- | ---------- | ---------------------- |
| Off-white  | Night      | 17.3 to 1              |
| Modal blue | Night      | 10.5 to 1              |
| Night      | Modal blue | 10.5 to 1              |
| Gray       | Night      | 7.6 to 1               |
| Deep blue  | White      | 5.2 to 1               |
| Modal blue | White      | 1.9 to 1, too faint    |

The web accessibility guidelines (WCAG) ask for at least 4.5 to 1 for normal-sized text. Modal blue and white are too
close for that, whichever one is the text, so use Deep blue on white pages.

Use these colors on the website, in pictures and in print. Launcher views use the theme's brushes, because people can
change the theme. See [Colors](#colors).

### Typeface

![The Onest typeface in four weights](docs/assets/brand/guide-typeface.svg)

The logo, the launcher and the website use [Onest](https://github.com/simpals/onest). It's free under the SIL Open Font
License and covers the Latin and Cyrillic alphabets. If you can't use Onest, use the system's default sans-serif.

| Weight        | For                               | Letter spacing | Line height |
| ------------- | --------------------------------- | -------------- | ----------- |
| Bold, 700     | Titles                            | −3%            | 1.1         |
| SemiBold, 600 | Buttons, labels, small headings   | −1%            |             |
| Regular, 400  | Body text                         | Normal         | 1.6 to 1.75 |

In titles, only the first word and names get a capital letter. Don't use all capitals, except in Mojang's notice below.

### Corners

The icon, and the launcher's buttons and cards, have smoothed corners. This shape is often called a squircle. The curve
of an ordinary rounded corner starts suddenly where the straight side ends. Ours starts 1.6 times the radius away from
the corner and tightens gradually.

- **In the launcher:** use `ui:SquircleBorder`.
- **In Figma:** set corner smoothing to 60%.
- **On a website:** you can use an ordinary `border-radius`, as ours does.

### Name and wording

Write Modal with a capital M. In our own text we use short, everyday words, and we say so when Modal can't do something.

| Write                           | Instead of                             | Why |
| ------------------------------- | -------------------------------------- | --- |
| Modal                           | MODAL, modal                           | Developers call a pop-up window a modal, so the name can be misread without its capital. |
| Modal Launcher                  | Modal launcher                         | Use the full name in titles, links and anywhere "Modal" alone could be unclear. After that, you can write Modal. |
| Modal, a launcher for Minecraft | Modal Minecraft, Minecraft Modal       | Minecraft is Mojang's trademark, so it can't be part of Modal's name. |
| Modal 1.4.1                     | Modal v1.4.1                           | We don't put a "v" before version numbers. |
| Instance                        | Profile, installation                  | This is the launcher's word for a copy of the game with its own version, mod loader, mods and worlds. |

A description you can copy, in one sentence:

> Modal is a free, open-source launcher for Minecraft: Java Edition.

As a paragraph:

> Modal is a free, open-source launcher for Minecraft: Java Edition on Windows and Linux. It downloads the right
> version of Java, installs the mod loader and keeps each setup in its own instance. It supports Vanilla, Fabric,
> Forge, NeoForge and Quilt. You can install mods and modpacks from Modrinth and CurseForge.

Add Mojang's notice to anything people could mistake for an official Minecraft page, such as a website or shop listing
about Modal:

> NOT AN OFFICIAL MINECRAFT PRODUCT. NOT APPROVED BY OR ASSOCIATED WITH MOJANG OR MICROSOFT.

### Screenshots

You can take your own screenshots of Modal, crop them and add arrows or notes without asking us.

- **Use a recent version.** If you're reviewing Modal, say which version it is. You'll find the number in
  Settings, under About.
- **Keep the interface as it is.** Don't add buttons, edit the text or present a mockup as the real launcher.
- **Look for other people's artwork.** Mod icons, modpack art and the Modrinth and CurseForge logos aren't ours. Check
  their owners' rules before you publish them.

### Permission

You can reuse Modal's code under the [GNU AGPL v3](LICENSE). That license doesn't cover the name or the logo, because
people use them to recognize official builds.

- **Allowed:** you can use the name and logo in articles, videos, streams, guides, wikis and lists of launchers, and to
  link to modallauncher.com. If your mod or tool works with Modal, you can say so.
- **Ask us first:** ask before you use the name or logo in ads, at events, on anything you sell or print in bulk, or
  in a way that suggests we're partners. Write to
  [privacy@modallauncher.com](mailto:privacy@modallauncher.com?subject=Modal%20brand). Modal is a volunteer project, so
  a reply can take a few days.
- **Not allowed:** don't use the name or logo for your own launcher, mod, server or company, or suggest that we made or
  approved it. If you share a changed version of Modal, give it its own icon and a name without "Modal" in it, and say
  that it's unofficial. You can still say it's based on Modal.

The full rules are in [section 5 of the Terms of Use](https://modallauncher.com/terms#brand).

# Interface

How Modal's interface is put together, so that a screen added next year looks like it was made with the rest. Each
section gives the rules first and the reasons after. The values here are the theme's
(`src/Modal.UI/Themes/Resources.axaml` and `Styles.axaml`). If the two ever disagree, the theme is wrong, or this file
is out of date. Fix whichever it is in the same change.

## Foundations

- **Spacing.** Every margin, padding and spacing is 0, 4 or a multiple of 8 (see [CONTRIBUTING.md](CONTRIBUTING.md)).
- **Colors.** Always a theme brush (`ModalSurfaceBrush`, `ModalTextSecondaryBrush`…), never a color written into a view.
  See [Colors](#colors).
- **Corners.** Squircles (`ui:SquircleBorder`), never plain rounded rectangles or circles.
- **Icons.** Lucide, through `<ui:LucideIcon Kind="..." />`.
- **A module's own icon** (`ModuleIcon`, sidebar only) takes the row's color and Modal's line weight, and can't draw past
  4 px around itself.
- **The top of a page.** Pages opened from the sidebar have a title row 40 high, and in Lines their first line is 88
  under the page's top on all of them, in every tab of Discover too (`Layout.PageHead` in `LayoutTokens.cs`). Nothing
  above it may wrap or come and go in a way that moves it.
- **Motion.** Short, and only where it explains a change. With **Reduce motion** on, nothing moves for decoration.

## Colors

`ThemePalette.cs` turns a theme's seven colors into every other one. `Resources.axaml` and `LinesMode.axaml` write out
what it makes of the two built-in themes, so change the recipe first and those values after. Lightness here is OKLCH's
(0 to 100), where equal steps look equal.

### Layers

| Layer         | Brush                    | Dark | Light | What sits there                          |
| ------------- | ------------------------ | ---- | ----- | ---------------------------------------- |
| Sidebar       | `ModalSidebarBrush`      | 14   | 94    | The sidebar, in Lines and in Cards       |
| Page          | `ModalWindowBrush`       | 18.5 | 97    | The page itself                          |
| Card          | `ModalSurfaceBrush`      | 23   | 100   | Cards, panels, default buttons           |
| Raised        | `ModalRaisedBrush`       | 25.5 | 100   | Pop-ups, menus, dropdowns                |
| Line          | `ModalBorderBrush`       | 31   | 88.5  | Card edges, separators                   |
| Strong line   | `ModalBorderStrongBrush` | 37.5 | 82    | The edge of something hovered, or a menu |

- The sidebar is the darkest layer in both themes. In dark, everything above it gets lighter, never darker.
- Steps are about 4 in dark and 2 to 3 in light, because dark shades look more alike.
- Hovering takes a layer about 3 lighter in dark and 2 darker in light.
- Fills on top of a layer (quiet buttons, the picked choice in a row of them) are see-through grays, so they work on all
  of the layers.

### Text

Three grays: `ModalTextBrush` for titles and what's being read, `ModalTextSecondaryBrush` for the line under it,
`ModalTextMutedBrush` for dates, counts and other details. All three are at least 4.5:1 on every layer, and the first is
at least 7:1.

### Accent

A scale of one blue, not a single color. It's `#5CC8FF` in dark. In light that blue is too pale for text or for a white
label, so light has a deeper one, `#006FBF`.

- `ModalAccentBrush`, then `ModalAccentHoverBrush` and `ModalAccentPressedBrush`, each a step deeper.
- `ModalOnAccentBrush` for words on it: white if that's readable, otherwise nearly black.
- `ModalAccentTextBrush` for links and accent words on a layer or on `ModalAccentSoftBrush`.
- `ModalAccentOnPictureBrush` over a picture, which is darkened in both themes.

### Colors with a meaning

Red deletes or warns of danger, amber warns, green says something worked. They're the same in every theme, whatever its
accent, and a set of them has one lightness, so none looks more urgent by accident. The loaders' five colors, the
letters' tiles and the modules' icons work the same way: one lightness, one strength, different hues.

### A theme in another hue

Take each neutral, make it up to 3 darker, add up to 0.02 of chroma and change the hue. `ThemePalette.Tinted` does this
for the presets, for a theme made from one color, and for Halloween and Christmas.

## Loading

A page that loads shows its own layout straight away, with a skeleton in each place, so nothing moves when the content
arrives. Don't draw the loading state separately: a copy of the layout stops matching it.

- `controls:Boned.IsLoading="{Binding ShowSkeleton}"` goes on the page's content.
- `<controls:Boned>` goes around each thing that loads: a tile, a title, a chip. Its skeleton is exactly as big as what's
  in it. Set `CornerRadius` to match. For a line of text, set `BoneHeight` (16 for a title, 12 for a caption).
- A picture that loads on its own sets `IsWaiting` too, so its skeleton stays until the picture is there.
- The view model fills the page with as many placeholders as it held last time.

The Screenshots page works this way. Lists elsewhere still have skeletons of their own.

## Buttons

### Sizes

A button's size comes from one class. Medium has no class.

| Size   | Class    | Height | Side padding | Text    | Corner radius | Icon alone | Icon with a label |
| ------ | -------- | ------ | ------------ | ------- | ------------- | ---------- | ----------------- |
| Tiny   | `tiny`   | 28     | -            | -       | 8             | 14         | -                 |
| Small  | `small`  | 32     | 16           | 13      | 8             | 16         | 16                |
| Medium | (none)   | 36     | 16           | 13.5    | 10            | 18         | 16                |
| Large  | `large`  | 44     | 24           | 14.5    | 12            | 20         | 18                |

Which size to use:

- **Large** is for the main actions of a page: Play on an instance's page, Install on a project's page, the buttons along
  the bottom of setup and of the welcome tour. In pop-ups, only for a permission's two answers and the sandbox.
- **Medium** is for everything else that stands on its own: toolbars, pop-ups' buttons, the actions on a result card.
- **Small** is for actions inside a row or a card that's already busy: Play on an instance row, Keep and Delete on a
  setting, Install on a recommendation.
- **Tiny** is only for an icon button inside something else: closing a toast, clearing a search box.

Buttons side by side are the same size. Pick the size of the most important one.

### Variants

A button has one variant at most. The variant says how much the button matters, not what it does.

| Variant | Class    | Looks like                           | Use it for                                                        |
| ------- | -------- | ------------------------------------ | ----------------------------------------------------------------- |
| Accent  | `accent` | Solid blue, semibold                 | The one main action on the screen                                 |
| Default | (none)   | The surface color with a thin border | A second action beside the main one (Import beside New instance)  |
| Soft    | `soft`   | Blue tint, blue text                 | A secondary action that still belongs to the main one             |
| Quiet   | `quiet`  | Gray fill that deepens on hover      | The same action repeated on every card or row, Cancel in a pop-up |
| Ghost   | `ghost`  | Nothing until hovered                | Cancel, Close, icon buttons, anything that shouldn't draw the eye |
| Danger  | `danger` | Red tint, solid red on hover         | Actions that delete or stop something                             |

- A screen or a dialog has one accent button. If two actions seem equally important, one of them isn't. Repeated
  actions (a Play on every row) are quiet, never accent: a list of blue buttons stops saying which one matters.
- Danger is for what can't easily be undone: deleting, stopping a game or a server. When a dialog asks first
  ("Delete Survival Plus?"), its confirming button is danger too.
- Cancel and Close are ghost, so they never compete with the action they sit beside. In a pop-up's row they're quiet.

### Icon buttons

- Add the `icon` class. The button becomes a square of its size's height, with no padding.
- Every icon-only button has a tooltip (`ToolTip.Tip`) naming what it does: "Close", "More", "Open on Modrinth". It's
  the button's only label, for screen readers too.
- Most are ghost. One that's a row's main action can be quiet, and one that deletes is danger, like any other
  button. A tiny one is always ghost.

### Icon and label

Put the icon and the label in a `StackPanel` with the `label` class:

```xml
<Button Classes="accent large" Command="{Binding PlayCommand}">
  <StackPanel Classes="label">
    <ui:LucideIcon Kind="Play" />
    <TextBlock Text="Play" />
  </StackPanel>
</Button>
```

The theme lays the row out horizontally, puts 8 between the icon and the label, centers them and sizes the icon.
The icon usually comes first. An icon after the label means the button leaves Modal (Open on Modrinth ↗) or opens a
menu (a chevron).

### What a view doesn't set

On a regular button, a view sets none of these: `Height`, `MinHeight`, `Padding`, `FontSize`, `FontWeight`,
`CornerRadius`, or `Width` on an icon button. Nor does an icon inside it set a `Size`. The size class sets all of
them.

A view may still set:

- `MinWidth`, so a group of buttons (Play, Stop, Cancel taking turns in one place) keeps one width.
- `HorizontalAlignment="Stretch"`, for a button that fills a column or a card.
- `Margin`, on the 8 px grid.
- `Foreground`, only for a button over a picture (white on a screenshot).

### States

The theme gives every variant all of these. A view never restyles them.

| State    | What changes                                                                                    |
| -------- | ----------------------------------------------------------------------------------------------- |
| Hover    | The background deepens one step. Danger turns solid red.                                        |
| Pressed  | A step deeper again, and the button shrinks to 97% (80 ms). With Reduce motion, only the color. |
| Focus    | When reached with the keyboard: an accent border (a text-colored one on an accent button).      |
| Disabled | 45% opacity and an arrow cursor. The tooltip still shows, and says why it's disabled.           |

Colors change in 80 ms. Slower feels like lag, and none at all looks like a flicker.

### Labels

- A verb first, in sentence case: "Install", "New instance", "Check for updates". Not "OK", and not "Yes" or "No":
  the label says what happens.
- One to three words. If more are needed, put them in the text above the button.
- The same action has the same word everywhere. It's always "Delete", never "Remove" on one screen and "Delete" on
  another for the same thing.
- A button that's working says so in place: its icon turns into a spinner and its label says what's happening
  ("Checking"), without the button changing size.

### Order

- In a dialog, Cancel comes first and the main action last, at the right: the eye ends where the hand goes.
- A danger action is never the default button, and never the one Enter presses in a dialog about deleting.

### Components

Some buttons have a look of their own, because they're something else that happens to be clickable: a sidebar item,
a filter chip, a list row. They set their own sizes in the styles named below and aren't checked against the rules
above. Make a new one only when the thing isn't a button to the person using it (a row, a tab, a swatch). If it looks
like a button, it's a regular button.

| Class                                         | What it is                                        | Styled in                         |
| --------------------------------------------- | ------------------------------------------------- | --------------------------------- |
| `nav`, `navtip`, `account`                    | The sidebar's items and its account button        | `AppStyles.axaml`                 |
| `caption`                                     | The window's minimize, maximize and close buttons | `Resources.axaml`                 |
| `menu-row`, `file-row`, `row`, `row-host`     | Rows in menus, lists and the file browser         | `AppStyles.axaml`, the view       |
| `chip`, `command`, `filter-chip`, `active-filter`, `filter-header`, `filters-toggle` | Chips, a server's commands and Discover's filters | `AppStyles.axaml` |
| `version-picker`, `picker`, `split-menu`      | Buttons that open a picker or a menu              | `AppStyles.axaml`                 |
| `look`, `glass`, `like`                       | An instance's icon and banner, buttons over a picture, the like heart | `AppStyles.axaml`, the view |
| `color-swatch`, `big`, `quick-color`, `preset`, `swatch`, `bar`, `tool` | Color pickers and the skin editor's tools | The view |
| `crumb`, `member`, `byline`, `creator`        | Breadcrumbs and people's names                    | The view                          |
| `quick`, `pick`, `link`, `mark`, `first-picture`, `switch-row`, `microsoft` | One-off controls in Home, the welcome tour, offline play, the sandbox dialog and sign-in | The view |

Whole cards that open something use `Theme="{StaticResource ModalCardButton}"`. Text links inside a sentence use
`Theme="{StaticResource ModalLinkButton}"`. Neither is checked against the rules above.

### Checking

```bash
dotnet run --project tests/Modal.Smoke -- buttons x
```

This reads every view and lists each regular button that breaks the rules: one that sets its own height, padding,
font size or corner radius, has more than one variant or size, sizes an icon, or is an icon button without a
tooltip. The list of components is in `tests/Modal.Smoke/ButtonRulesSmoke.cs`. Keep it the same as the table above.

The checker can't tell whether a screen has one accent button, or whether buttons in a row share a size. Look at the
screens for those.

### Changing the rules

To add a size or a variant, change the theme, this file and the checker in one pull request, and include before and
after snapshots of the screens it touches. A one-off exception for a single screen isn't a new rule. Either the
screen changes, or the rule does.

## Pop-ups

A pop-up is one of Modal's own windows inside the window: a question, a form, a list to go through. Each is a view in
`src/Modal/Views/Dialogs`, shown by `DialogService` one at a time.

### Sizes

A pop-up's width comes from one class beside `dialog`. Medium has no class. Its height is what's in it.

| Size   | Class   | Width | Use it for                                                               |
| ------ | ------- | ----- | ------------------------------------------------------------------------ |
| Small  | `small` | 440   | A question, or one thing to type or pick (delete, name a category)       |
| Medium | (none)  | 520   | A few fields or a short list, or something to read before going on       |
| Large  | `large` | 640   | A form with several parts, or a list with something to do on each row    |
| Wide   | `wide`  | 900   | A picture to work on (the banner editors)                                |

```xml
<UserControl ... x:Class="Modal.Views.Dialogs.ExampleView" Classes="dialog large">
  <DockPanel Classes="dialog-frame">
    <Grid DockPanel.Dock="Top" ColumnDefinitions="*,Auto" ColumnSpacing="16">
      <StackPanel Classes="dialog-head">
        <TextBlock Text="New server" Classes="dialog-title" />
        <TextBlock Text="Pick what runs it and a Minecraft version." Classes="dialog-text" />
      </StackPanel>
      <Button Grid.Column="1" Classes="ghost icon dialog-close" Command="{Binding DismissCommand}" ToolTip.Tip="Close">
        <ui:LucideIcon Kind="X" />
      </Button>
    </Grid>
    <ui:DialogButtons DockPanel.Dock="Bottom">
      <Button Classes="quiet" Content="Cancel" Command="{Binding CancelCommand}" />
      <Button Classes="accent" Content="Create server" Command="{Binding CreateCommand}" />
    </ui:DialogButtons>
    <ui:DialogBody>
      <StackPanel Spacing="24"> ... </StackPanel>
    </ui:DialogBody>
  </DockPanel>
</UserControl>
```

### Parts

| Part                          | Class or control   | What the theme gives it                                                     |
| ----------------------------- | ------------------ | --------------------------------------------------------------------------- |
| Frame                         | `dialog-frame`     | 32 at the sides, 24 above and below. In a `StackPanel`, 24 between parts    |
| Title and text                | `dialog-head`      | 8 between them                                                              |
| Title                         | `dialog-title`     | 18 semibold, up to three lines                                              |
| Text under it                 | `dialog-text`      | 13, secondary                                                               |
| The X                         | `dialog-close`     | Its place in the top right corner (`over` when it isn't in the title's row) |
| Middle                        | `ui:DialogBody`    | 24 to the title and the buttons, at most 600 high, scrolls                  |
| Buttons                       | `ui:DialogButtons` | Two at most, half the row each, 8 apart. One on its own fills the row       |
| A module's permission answers | `dialog-answers`   | Half the width each, large                                                  |

- A short pop-up is a `StackPanel` with its parts in order. One that can get long, or has a picture, is a `DockPanel`
  with a `DialogBody`.
- Inside, groups are 24 apart, and a field's label (`overline`) is 8 above the field.
- With nothing under the middle, the frame also has `open-bottom` and the `DialogBody` `IsOverButtons="False"`, so what
  scrolls runs to the edge. `open-top` and `IsUnderTitle="False"` do the same at the top.
- A notice (`notice`, `notice warning`, `notice danger`) sets no text or icon size.

### Title and text

- The title says what the pop-up does ("New server", "Copy a player's skin") or what happened ("Malware found"). When it
  asks before doing something, it's the question, with the name in it: "Delete Survival Plus?". Not "Are you sure?".
- Sentence case, with no full stop.
- The text under it says what isn't in the title: what stays, what goes, what comes next. Leave it out if there's nothing.

### Buttons

The rules for buttons apply here too. On top of those:

- Two at most. They're medium, equally wide, and fill the row at the bottom, which stays in view when the middle scrolls.
  The way out comes first, the main action last.
- Buttons that take turns (Fix, then Play again) share one place: a `Panel` in the `DialogButtons`, with one shown at a time.
- A third thing you can do goes in the middle, beside what it's about: "Remove banner" by the picture, "Stop sharing" by
  the link, "View logs" under the line from the log. It's a small button or a link. If it's only another way back, it
  takes the way out's place (Back instead of Cancel on a second step).
- When a label doesn't fit in half the row, the two go under each other by themselves, the main one on top.
- A line of text about the buttons goes above them, 16 away, not beside them.
- One accent button at most, or one danger button when it deletes something. The way out is quiet, not ghost: half a row
  with nothing in it doesn't look like a button.
- The way out is "Cancel" when closing drops what you were doing, and "Close" when there was nothing to drop. If staying
  as you are is a choice of its own, it says so ("Don't play", "Play without changing").
- A module's pop-up follows this too: its first two buttons share the row, and a third is shown above it.
- When a module asks for permission, the two answers are large (`dialog-answers`).

### Closing

- Escape and a click outside close a pop-up, unless it's in the middle of something that can't be stopped, is the
  critical update's lock, or asks for the Terms of Use after an update. Those two have no X either: the lock ends with the
  update, and the Terms with "Agree and continue" or "Close Modal". Opened from Settings, the Terms close like any other.
- Large and wide pop-ups have an X, as the way out at the bottom is far from the title. So do ones with nothing at the
  bottom, Sign in, the sandbox, and a module's own (the X is Modal's, and the module can't take it away). Other small
  and medium ones have Cancel or Close, and no X, with a picture or without.
- An X only closes. Where closing also starts the game (a friend's mods, asked before playing), there's no X, only buttons
  that say what they do.

### What a view doesn't set

On the view: `Width`, `Height` or a minimum or maximum of either. On the frame, the X and the row of buttons: `Margin` or
`Spacing`. On the title and its text: font size, weight, wrapping or color. On a `DialogBody`: `Gap`, `Side`, `MaxHeight`
or `Margin`.

### A layout of their own

| Pop-up         | What's different                                                                                    |
| -------------- | --------------------------------------------------------------------------------------------------- |
| Settings       | 900×640 with its sections down the left. In `Views/Pages`, not checked                              |
| What's new     | 720×680 whichever tab is open, so it doesn't jump, with a `big` title and its picture beside that   |
| Sign in        | Centered, one picture over all its steps (`dialog-frame picture`), a `big` title on the first one   |
| Pack versions  | A list with a button on each row, and only the X to close it                                        |
| Sandbox        | Led by its picture (`dialog-frame picture`), with its switch and Cancel as wide as the pop-up       |

### Pictures

A pop-up that asks something or tells you what happened has a picture at the top. Forms and lists to pick from don't.
The pictures are in `src/Modal/Controls/Scenes`, drawn with blocks seen from the same corner as the one in the logo.

- **It shows the real thing.** The instance that's about to be deleted, with its own icon. The player who signs out, with
  their own head. The mods in the list, with their own pictures. `BlockArt` makes a block out of any of those.
- **It shows what the button does.** With the pointer on the main button, or when you tab to it, it starts: the block
  comes apart, the floor opens, the pack lines up over the instance. It goes back when you leave. Set `ArmedBy` to that
  button and the scene does the rest.
- **It says how final it is.** Something deleted for good breaks into pieces. Something that goes to the Recycle Bin
  drops through the floor whole. Something replaced is pushed out by what replaces it.
- **It doesn't hold anything up.** What you asked for starts when you press the button. If the picture has an ending, the
  pop-up stays for it, 0.4 to 0.8 seconds (`Finish` instead of `Close` in the view model). Escape, a click outside or
  another pop-up ends that at once.
- **It says nothing the words don't.** Someone who can't see it, or has Reduce motion on, misses nothing. With Reduce
  motion it shows how things end up, without moving, and the pop-up closes straight away.
- It's 168 high, and 112 in a low window. It scrolls with the words, so the buttons stay in view. A view sets no size on
  it, and nothing goes on top of it.
- Colors come from the theme: the accent for what goes on, the danger color for what's lost, the success color for what
  worked. It has to be clear in light and dark.

| Picture         | Where                                                                                             |
| --------------- | ------------------------------------------------------------------------------------------------- |
| `ConfirmScene`  | Every yes-or-no question (`ConfirmPicture` says what happens to what)                             |
| `AskScene`      | A module's question: its request, held behind glass until you let it through                      |
| `ModuleScene`   | Adding a module, with a light for each permission you turn on                                     |
| `PlaceScene`    | Where something gets installed                                                                    |
| `ModsScene`     | A change to many mods: another loader, a pack's update, a friend's mods                           |
| `CrashScene`    | A crash, and Modal fixing it                                                                      |
| `CriticalScene` | The critical update, filling in as it downloads                                                   |
| `MalwareScene`  | Malware found, with a block for each file                                                         |
| `BlockedScene`  | An install stopped for malware: the block, or the pieces of it that are, shut behind red glass    |
| `FontScene`     | The minecraft2shell notice                                                                        |
| `OfflineScene`  | Offline, and trying again                                                                         |
| `LoginScene`    | Signing in, in the welcome tour too                                                               |
| `SandboxScene`  | The sandbox                                                                                       |
| `VersionScene`  | What's new                                                                                        |

### Steps

When a pop-up goes from one step to the next, the steps are in a `controls:StepPanel`, with `StepPanel.IsShown` on each.
The one leaving clears out, the next one comes in, and the height follows, so the pop-up doesn't jump.

### In a small window

Every pop-up has to work in the smallest window Modal has (900×560): nothing in it may be cut off, and nothing may lie
on top of something else.

- **They scroll by themselves.** Pop-ups are shown in `DialogScroll`, which scrolls one that's taller than the window and
  narrows one that's wider. A new pop-up gets this without doing anything.
- **A long one keeps its buttons in view.** With a `DialogBody`, only the middle scrolls until the pop-up is 360 high.
  Below that, all of it does.
- **Never give the middle a fixed height in a `StackPanel`.** With too little room it doesn't shrink, it runs over what's
  below it.
- **Lines show where it scrolls.** `DialogBody` keeps the scroll bar at the pop-up's edge, and draws a line from edge to
  edge under the title and over the buttons while there's more to see than fits.

### Icons

**No icons in boxes.** A pop-up's title, and the things listed in it, are words. An icon in a colored tile beside them
only says the same again. A project's own picture is fine, and so are icons in buttons and in notices.
Modules are the exception: a module's pop-ups show its own icon in its own color (on its block, when there's a picture),
and each permission its icon.

### Checking

```bash
dotnet run --project tests/Modal.Smoke -- popups x
```

This reads every pop-up's view and lists what breaks the rules: a width, margin or text size of its own, a missing part,
a large one without an X, buttons of the wrong size. It can't tell whether the words are right or whether the size suits
what's in it. Open the pop-up for those, also in the smallest window, and use every control in it.

To change a rule, change the theme, this file and the checker (`tests/Modal.Smoke/PopupRulesSmoke.cs`) in one pull request.
