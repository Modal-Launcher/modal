# Modal icons: design guidelines

Modal's own icons (Settings › Advanced › Icons › Modal). They're drawn as geometry in `generate.mjs`, which checks the
rules marked **[checked]** and refuses to write an icon that breaks one. The rest are for the person drawing.

The set should read as Modal's at a glance: rounded, heavy and calm, built from squircles like Modal's own boxes and
logo, and fundamentally not another set's drawing with new corners.

## 1. Canvas

- **24 × 24 grid**, shown at 16–20 px (the sidebar uses 18). Designed for 18: check every icon there first.
- **Live area 2–22.** Everything drawn, including half of each line's width, stays inside it. **[checked]**
- **Keylines.** An icon's main form fits one of these (outer edges, not the line's centre), so different icons carry
  the same visual weight:

  | Shape | Outer size | For |
  |---|---|---|
  | Circle | 20 Ø | round things (the compass) |
  | Square | 18 × 18 | squircle containers (the face, the portrait, the cards) |
  | Portrait | 16 × 20 | tall things (the server tower) |
  | Landscape | 20 × 16 | wide things (a picture) |

  A circle is drawn larger than a square on purpose: at the same size it looks smaller.

## 2. Line

- **One weight: 2.5** (Lucide's is 2). Centred on the path, round caps, round joins. Never thinner for detail: if a
  detail doesn't fit at 2.5, the detail goes.
- **Terminals stay round** and never point at another part from close by (see gaps).

## 3. Corners: squircles

- Every corner is a **squircle corner**: one curve that leaves each straight side with no bend at all, so a corner
  flows out of its sides the way Modal's boxes do (a circular arc starts bending at once, which reads as "stuck on").
- Three radii, nothing in between (the radius of the circle a corner looks like, on the line's centre):

  | Radius | For |
  |---|---|
  | 4 | containers (squares, frames, the portrait) |
  | 1.5 | solid cores (cards, knobs, the door) |
  | 0.8 | small parts and points (the needle, a roof's peak) |

- **Concentric**: a part inside a container has a smaller radius than the container's inner edge, never a larger one.

## 4. Outline and a solid core

- Each icon is a **heavy outline plus one solid part**, the core of what it means: the door, the card you're on, the
  needle, the knob, the person. Lucide is outline only; this is what makes the set Modal's.
- **At most two solid parts**, and two only when they're the same thing twice (eyes, knobs) or one thing in two
  pieces (head and shoulders, hill and sun). **[checked]**
- **Never all solid.** A whole icon drawn solid stands out from the set as a different style. When an outline can't
  hold a shape's narrow details at 18 px, drop the details (the jigsaw piece has no socket) or put the detail in a
  ring (the warning's exclamation), rather than filling it in.
- **A mark is its own core.** A plain mark (a check, an X, a plus, a chevron, the play triangle) is one heavy line or
  outline with no solid part.
- **One shape, not two parts glued together.** Where a line runs into a solid part (an arrow's shaft into its head),
  the solid's neck is exactly the line's width and its inside corners are rounded, so the two read as one shape.
- **Small round dots are out**: a dot under 3 across is a speck at 18 px. Use a short solid bar (2.5 × 4 or more).
- **A solid part is never smaller than 2.5 across** (it would be a speck at 18 px). **[checked]**
- A solid part either **floats** (clear of every line, see gaps) or **sits on** a line (overlapping it by at least half
  its width, like a door on a floor). Never in between.

## 5. Space

- **Gap ≥ 1.75** between any two parts that don't touch: edge to edge, after line widths and round caps. **[checked]**
- **No near misses.** Parts either clearly touch (overlap by at least half a line) or clearly don't (the gap above).
  A sliver of 0–1.75 is the most common way an icon goes muddy at small sizes. **[checked]**
- **Counters** (the open space inside a form) are at least 3 across, so the form stays open at 18 px.

## 6. Form

- **Front-facing and flat.** No perspective, no tilt, no shadows.
- **Symmetrical** where the thing is; otherwise balanced around the centre (12, 12).
- **Diagonals at 45°.**
- **Fewest parts that still say it.** Two or three parts per icon; a fourth has to earn its place at 18 px. Small
  marks joined to a line (a compass's points, a sun's rays) count as detail on that line, not as parts.
- **Obvious beats clever.** Where everyone already looks for one picture (a gear for settings), draw that picture in
  Modal's way rather than a new one.

## 7. Metaphors

Modal's own pictures, chosen for what the page is in Modal rather than taken from another set:

| Page | Icon | Why |
|---|---|---|
| Home | roof floating over squircle walls, solid door on the floor | home, with Modal's squircle walls |
| Instances | a solid game card with another behind it | each instance is its own game |
| Discover | a compass ring, its four points marked, a solid needle | finding things; the ring is round because compasses are |
| Skins | a blocky face, solid square eyes | a skin's front, as Minecraft draws it |
| Screenshots | a picture: solid hill on its floor, solid sun | a picture you took |
| My servers | one squircle tower split into two units, a solid drive slot in each | a machine that runs |
| Settings | a six-tooth gear with a solid hub | what everyone looks for |
| Account | a squircle portrait with a solid person | you |

Discover's tabs (the same picture wherever that thing appears in Modal):

| Tab | Icon | Why |
|---|---|---|
| Mods | a jigsaw piece outline: knobs out on its top and right | a piece that adds on |
| Modpacks | a chest, the lid's seam across it, a solid latch | many things packed together |
| Resource packs | a squircle tile checkered with two solid squares | a texture |
| Data packs | braces around a solid block | what a data pack is written in |
| Shaders | a solid sun with short rays | light |
| Worlds | a grass block's side, the solid grass dripping over the dirt | a world, as Minecraft draws one |
| Skins, Servers | as on the sidebar | |

Actions:

| Action | Icon | Why |
|---|---|---|
| Upload, import | a solid arrowhead rising out of a squircle tray | |
| Next, Back | a round-capped shaft flowing into a swept solid head | |
| Create a skin, edit | a leaning pencil: squircle body, solid point | drawing |
| From a file | a page with its corner cut, a solid plus on it | adding a file |
| From a player | a blocky face over another behind it | their skin, copied |

Everywhere (the 25 icons Modal shows most, counted in its code; each built from the parts above):

| Icon | Drawn as | From |
|---|---|---|
| Getting ready (spinner) | three quarters of a ring | Discover's ring |
| Download | a solid arrowhead landing in a squircle tray | Upload, turned round |
| Close (X), Add (+) | two heavy lines, turned for the X | a mark is its own core |
| Done (check) | one heavy line, a squircle joint | a mark is its own core |
| Delete | a squircle bin clear of its lid, a solid handle on the lid | |
| Open folder | a squircle folder, its tab at 45°, what's in it solid | |
| Open in the browser | a frame open at a corner, Next's shaft and solid head leaving it | Next |
| Play | a squircle triangle, outlined | a mark is its own core |
| Search | a ring lens, a solid handle at 45° | |
| Time | the ring, its hands one solid piece at three o'clock | Discover's ring |
| Refresh, Undo | arcs of the ring, each carrying Next's solid head round | Discover's ring, Next |
| Warning | the ring, a solid exclamation (its dot a short bar) | Discover's ring, like About (a triangle can't hold the exclamation clear of its sides at 18 px) |
| Liked, donate | a heart, outlined | |
| Chevrons | the House's roof, turned | Home |
| Offline | two arcs of a signal, a solid source, struck through at 45° | |
| Tag | a squircle tag leaning on its point, a solid eyelet | |
| Stop, maximize | the plain squircle on the square keyline | |
| Filters | two rails, a solid knob on each | |
| About (i) | the ring, a solid i (its dot a short bar) | Discover's ring |
| The web | the ring, its equator, a solid meridian | Discover's ring |
| Copy | Instances' card behind, an outlined copy in front with a solid line on it | Instances |
| People | the account's person solid in front, another outlined behind | Account |
| Console | a squircle screen, a prompt (the roof on its side), a solid cursor | Home's roof |

## 8. Checking

- `node tools/modalicons/generate.mjs` checks the rules marked **[checked]** and stops on the first icon that breaks
  one, saying which parts and by how much.
- Then look: `snapshots --modal-icons` draws every icon at 96 px (corners and gaps) and at 18 and 16 px (the real
  sizes), in dark and light (`--new-only`: the 25 added last). An icon is done when it reads at 18 px in both themes.
