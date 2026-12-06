# Plugin API (for aldebaran.ink)

What the server needs so the app can install Workshop plugins by short code.
Base URL: `https://aldebaran.ink/api`. Errors look like `{ "error": "message" }`.

## Codes

6 characters from `0123456789ABCDEFGHJKMNPQRSTVWXYZ` (Crockford Base32), picked with a
cryptographically secure RNG as `alphabet[randomByte & 31]`. Shown as `K7Q-F9X`.

The app accepts 4–12 characters, ignores dashes and spaces, upper-cases, and reads `O` as `0` and
`I`/`L` as `1`. It sends the normalized code, so the server only needs exact matches.

## 1. Download a plugin (used by the app)

```http
GET /api/plugins/K7QF9X
```

| Status | Meaning |
|--------|---------|
| `200` | The plugin's Lua source as the raw body (`text/plain; charset=utf-8`), at most 256 KB. |
| `404` | No plugin with that code. |

The app stores the plugin under this URL, so adding the same code again fetches the latest version.

## 2. Publish a plugin (used by the website or a developer)

```http
POST /api/plugins
Content-Type: application/json

{ "name": "Stacker", "source": "name = 'Stacker'\ntool('Stack', function() ... end)" }
```

| Status | Meaning |
|--------|---------|
| `201` | `{ "code": "K7QF9X", "display": "K7Q-F9X", "editKey": "…" }`. Show `display`; keep `editKey` secret. |
| `400` | Missing name or source, or source over 256 KB. |

On a code collision, generate a new code and retry on the server.

## 3. Update a plugin

```http
PUT /api/plugins/K7QF9X
Authorization: Bearer <editKey>
Content-Type: application/json

{ "name": "Stacker", "source": "…" }
```

| Status | Meaning |
|--------|---------|
| `200` | `{ "code": "K7QF9X" }` |
| `401` | Missing `Authorization` header. |
| `403` | Wrong edit key. |
| `404` | No plugin with that code. |

`editKey` is 32 random bytes, hex or base64url, made by the server. Store only its hash.
