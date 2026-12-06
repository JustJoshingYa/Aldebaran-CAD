# Workshop plugins

Plugins are Lua files that add tools to the Workshop's **Plugins** bar (Part bar → Plugins).

## Installing

1. Publish the `.lua` file to aldebaran.ink to get a short code like `K7Q-F9X` (see
   [PLUGIN_API.md](PLUGIN_API.md)), or host it at any `https://` link.
2. In the app: Plugins → **Add**, then type the code or link. In the Editor, copy it first; Add
   reads the clipboard.
3. Tap a plugin to turn it on or off. Tap **Remove**, then a plugin, to delete it.

Adding the same code or link again updates the plugin.

## API

```lua
name = "Stacker"                       -- shown in the bar

tool("Stack", "publish", function()     -- label, optional icon, action
  local part = cad.selected()
  if not part then say("Select a part first") return end
  cad.add{ shape = part.shape, x = part.x, y = part.y + part.h, z = part.z,
           w = part.w, h = part.h, d = part.d, color = part.color }
end)
```

| Call | Does |
|------|------|
| `tool(label, [icon], fn)` | Adds a ring button. Icons are Material Icons names the app already has; others show as a puzzle piece. |
| `say(text)` | Shows text on the Workshop panel. |
| `cad.parts()` | List of every part. |
| `cad.selected()` | The selected part, or `nil`. |
| `cad.add{...}` | Adds a part and returns it. |
| `cad.set(part, {...})` | Changes the fields given. |
| `cad.delete(part)` | Deletes a part. |
| `cad.select(part)` | Selects a part (`nil` clears). |

A part is a table: `id, shape, x, y, z, w, h, d, turn, tilt, color`. Sizes and positions are in mm;
`y` is height above the bench; `turn` and `tilt` are degrees. Shapes: `box`, `cylinder`, `sphere`, `wedge`.

Each tool tap is one undo step. The model can only change inside a tool, not while the file loads.

## Limits

- Lua's standard library without `io`, `os` (except time), `load`, `require` or `dofile`.
- A tool or file that runs too long (about 20 million steps) is stopped.
- Files up to 256 KB.
