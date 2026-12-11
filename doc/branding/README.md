# Branding

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="banner/meety-nexus-banner-dark.svg">
    <img alt="Meety Nexus" src="banner/meety-nexus-banner-light.svg" width="100%">
  </picture>
</p>

Meety Nexus belongs to the family of
[Meety](https://github.com/russlank/meety/tree/main/doc/branding) and follows its
branding guide: the same colours, the same lettering, the same typeface in the
applications. It has a symbol of its own.

## The symbol

| Meety Nexus | Nexus Admin |
|---|---|
| <img src="icon/nexus-icon.svg" width="96" alt="Two people connected to an N, on teal"> | <img src="icon/nexus-admin-icon.svg" width="96" alt="The same symbol on dark blue"> |

Meety's two people form an **M**. Here two people stand apart, and the line
between them connects them to an **N**: that is what a call does. The parts are
the same, two heads and round strokes in two tones. The dark background of Nexus
Admin tells the two tabs of a browser apart.

## Colours

| Role | Light | Dark |
|---|---|---|
| Left person | `#0D9488` | `#2DD4BF` |
| Right person | `#14B8A6` | `#99F6E4` |
| "meety", text | `#102B3B` | `#F0FDFA` |
| "nexus", buttons, links | `#0F766E` | `#2DD4BF` |
| Secondary text, borders of fields | `#526873` | `#B4CFD2` |
| Page | `#F0FDFA` | `#0B202A` |
| Card | `#FFFFFF` | `#12303D` |
| Warning, decline, delete | `#B3261E` | `#FF9D95` |

Every text colour has a contrast of at least 4.5 to 1 on page and card.

## Files

| File | Use |
|---|---|
| `logo/meety-nexus-logo-*.svg` | Logo with the full name: web client, documents |
| `logo/nexus-logo-*.svg` | Short logo, where the name of the family is known: Nexus Admin |
| `icon/nexus-symbol-*.svg` | Symbol alone, without background |
| `icon/nexus-icon*`, `icon/nexus-admin-icon*` | Icons with background; the 512 pixel one for Docker Hub and similar pages |
| `icon/*-favicon*` | Icons for the tabs of a browser |
| `banner/meety-nexus-banner-*` | Top of the README |
| `banner/meety-nexus-social-preview.png` | Preview picture of the repository on GitHub |

`light` and `dark` name the background a file is made for. The SVG files are the
originals; they need no font. After changing one, export its PNG and ICO files
again and copy what the applications use into their `public` folders.

## Rules

- Keep proportions and colours, and leave some space around the logo.
- Logo at least 140 pixels wide, symbol at least 24; smaller only as favicon.
- Write **Meety Nexus** and **Nexus Admin** in texts; lower case only in the logo.
- No locks or shields: they would promise more than the application does.
- Texts in the applications use Manrope. Nexus delivers it itself, under the
  [SIL Open Font License](../../src/Meety.Nexus.Web/public/licenses/manrope-OFL.txt).
