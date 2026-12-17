# Diagram style guide

**What this is:** the rules for drawing the SVG diagrams used in these docs. Read it before you add or change a diagram, so every picture looks like it belongs to the same family. The working example is [`_template/example.svg`](_template/example.svg).

![Example diagram](_template/example.svg)

## Where files go

- Path: `docs/assets/images/<section>/<kebab-name>.svg`, for example `code-flow/chat-observe-request.svg`.
- `<section>` is one of `overview`, `code-flow`, `components`, `extending`, `engineering`, `decisions`. Diagrams for a component subfolder (such as `chat-middleware`) go in `components/` and are named with the subfolder as a prefix, for example `components/chat-middleware-pipeline.svg`.
- Names are lowercase, words joined by hyphens, no spaces, no version numbers.
- Diagrams are hand-written SVG. Do not export from a tool that embeds fonts or base64 images.

## Canvas

- Always set `viewBox` (for example `0 0 1000 400`). Do not set fixed `width` or `height`, so the image scales to 100% of its container.
- Use 1000 units wide as the standard. Height is whatever the content needs.
- Draw a full-size `<rect fill="#F7F8F3">` first so the diagram has a paper background when opened alone.
- Add `role="img"`, `aria-labelledby`, a `<title>` and a `<desc>` (one or two sentences saying what the picture shows). The `<desc>` is the text alternative for screen readers.
- The file must be valid XML. Check with `xmllint --noout file.svg`.

## Colors (only these)

| Use | Color |
|---|---|
| Text, outlines, arrows | navy `#002C3E` |
| Background | paper `#F7F8F3` |
| Box fill (normal) | white `#FFFFFF` |
| Box fill (support / external systems) | teal `#78BCC4`, navy text |
| Box fill (core / emphasis) | navy `#002C3E`, white text |
| Accent: step number dots, highlights, planned borders | coral `#F7444E` |
| Light lines and borders | gray `#E4E7E0` |

Rules:

- Coral is for fills, dots and borders only. Never put coral text on paper or white (contrast is too low). Navy text goes on a coral dot.
- Teal text is allowed only on a navy fill.
- Do not add other colors or gradients.

## Fonts and sizes

- `font-family: "Atkinson Hyperlegible Next", system-ui, -apple-system, "Segoe UI", Roboto, sans-serif` on every `<text>`. Do not load external fonts.
- At the 1000-unit width: box titles 18px bold, sub-labels and arrow labels 14px, step numbers 16px bold. Nothing below 13px.
- Every label must fit fully inside its box with at least 10 units of padding. Break long labels into two `<text>` lines instead of shrinking them.
- Use `text-anchor="middle"` and place the baseline so text sits visually centered.

## Boxes and arrows

- Boxes: `rx="10"`, stroke 2. Keep a grid; align edges and equal gaps (80 to 100 units between boxes).
- Flow direction: left to right, or top to bottom. Avoid crossing arrows.
- Arrows: navy stroke 2.5, with `marker-end` pointing to the target. Define the marker once in `<defs>`. Arrows must not overlap box text.
- Number the steps with a coral dot (r=14) holding a navy number. The numbers must match the numbered steps in the page text.
- **Planned things** (not built yet) use a dashed coral border (`stroke-dasharray="8 6"`, stroke 3) and the word "Planned" in the label. Never draw planned parts the same as shipped parts.
- Group boxes (for example "Package: Semdis.InMemory") use a light gray `#E4E7E0` stroke rectangle behind the children, with the group name at the top-left in 14px bold.

## Using a diagram in a page

Markdown:

```markdown
![Alt text that says what the diagram shows](../assets/images/<section>/<name>.svg)
```

HTML (inside an `.content` block):

```html
<figure class="diagram">
  <img src="../assets/images/<section>/<name>.svg" alt="Alt text that says what the diagram shows">
  <figcaption><strong>Figure 1.</strong> One sentence caption that repeats the key idea.</figcaption>
</figure>
```

Always write real alt text. Always check the SVG matches the code it describes.

## Checklist before you commit a diagram

1. `xmllint --noout` passes.
2. Opens in a browser and every label is inside its box.
3. Only palette colors. No coral text.
4. Planned parts are dashed.
5. Step numbers match the text.

## Related

- [Writing guide](../../CONTRIBUTING.md)
- [Docs home](../../README.md)
