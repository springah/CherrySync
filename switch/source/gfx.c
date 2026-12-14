// Minimal software renderer: a cached back buffer, alpha blending, rounded panels and
// pre-rendered font sheets from romfs (made by art/make_art.cs).
#include "gfx.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <math.h>

typedef struct { u32 cp; u16 x, y, w, h; s16 ox, oy, adv; } Glyph;
typedef struct { u16 line, ascent, count, aw, ah; Glyph *g; u8 *atlas; Glyph *ascii[128]; } Font;

static Framebuffer fb;
static u32 *back, *bgImg, *logoImg, *wordImg, *icons[ICO_COUNT];
static Font fonts[F_COUNT];
static const char *fontFiles[F_COUNT] = { "romfs:/f_title.bin", "romfs:/f_head.bin", "romfs:/f_big.bin",
                                          "romfs:/f_body.bin", "romfs:/f_bold.bin", "romfs:/f_small.bin" };

static void *loadFile(const char *path, size_t *len) {
    FILE *f = fopen(path, "rb"); if (!f) return NULL;
    fseek(f, 0, SEEK_END); long n = ftell(f); fseek(f, 0, SEEK_SET);
    void *p = malloc(n); if (p && fread(p, 1, n, f) != (size_t)n) { free(p); p = NULL; }
    fclose(f); if (len) *len = n; return p;
}
static u16 rd16(const u8 *p) { return p[0] | p[1] << 8; }
static bool loadFont(Font *F, const char *path) {
    size_t n; u8 *b = loadFile(path, &n);
    if (!b || n < 14 || memcmp(b, "SKFT", 4)) { free(b); return false; }
    F->line = rd16(b + 4); F->ascent = rd16(b + 6); F->count = rd16(b + 8); F->aw = rd16(b + 10); F->ah = rd16(b + 12);
    size_t gsz = 18, o = 14;
    if (o + F->count * gsz + (size_t)F->aw * F->ah > n) { free(b); return false; }
    F->g = calloc(F->count, sizeof(Glyph));
    for (int i = 0; i < F->count; i++, o += gsz) {
        Glyph *g = &F->g[i];
        g->cp = rd16(b + o) | (u32)rd16(b + o + 2) << 16; g->x = rd16(b + o + 4); g->y = rd16(b + o + 6);
        g->w = rd16(b + o + 8); g->h = rd16(b + o + 10);
        g->ox = (s16)rd16(b + o + 12); g->oy = (s16)rd16(b + o + 14); g->adv = (s16)rd16(b + o + 16);
        if (g->cp < 128) F->ascii[g->cp] = g;
    }
    F->atlas = malloc((size_t)F->aw * F->ah); memcpy(F->atlas, b + o, (size_t)F->aw * F->ah);
    free(b); return true;
}

bool gfxInit(void) {
    if (R_FAILED(romfsInit())) return false;
    back = malloc(SCR_W * SCR_H * 4);
    size_t n;
    bgImg = loadFile("romfs:/bg.rgba", &n);   if (bgImg && n != SCR_W * SCR_H * 4) { free(bgImg); bgImg = NULL; }
    logoImg = loadFile("romfs:/logo112.rgba", &n); if (logoImg && n != 112 * 112 * 4) { free(logoImg); logoImg = NULL; }
    wordImg = loadFile("romfs:/wordmark.rgba", &n); if (wordImg && n != WORD_W * WORD_H * 4) { free(wordImg); wordImg = NULL; }
    static const char *icoFiles[ICO_COUNT] = { "romfs:/ico_mask.rgba", "romfs:/ico_rosary.rgba", "romfs:/ico_shard.rgba", "romfs:/ico_geo.rgba", "romfs:/ico_essence.rgba" };
    for (int i = 0; i < ICO_COUNT; i++) { icons[i] = loadFile(icoFiles[i], &n); if (icons[i] && n != ICO_SIZE * ICO_SIZE * 4) { free(icons[i]); icons[i] = NULL; } }
    for (int i = 0; i < F_COUNT; i++) if (!loadFont(&fonts[i], fontFiles[i])) return false;
    framebufferCreate(&fb, nwindowGetDefault(), SCR_W, SCR_H, PIXEL_FORMAT_RGBA_8888, 2);
    framebufferMakeLinear(&fb);
    return back != NULL;
}
void gfxExit(void) { framebufferClose(&fb); romfsExit(); }

void gfxBegin(void) {
    if (bgImg) memcpy(back, bgImg, SCR_W * SCR_H * 4);
    else for (int i = 0; i < SCR_W * SCR_H; i++) back[i] = 0xFF09070E;
}
void gfxPresent(void) {
    u32 stride; u8 *dst = framebufferBegin(&fb, &stride);
    for (int y = 0; y < SCR_H; y++) memcpy(dst + y * stride, back + y * SCR_W, SCR_W * 4);
    framebufferEnd(&fb);
}

static inline void blend(int x, int y, Col c, u32 a /*0..255*/) {
    if ((unsigned)x >= SCR_W || (unsigned)y >= SCR_H || a == 0) return;
    u32 *p = &back[y * SCR_W + x], d = *p;
    if (a >= 255) { *p = 0xFF000000 | c.b << 16 | c.g << 8 | c.r; return; }
    u32 ia = 255 - a;
    u32 r = (c.r * a + (d & 0xFF) * ia) / 255, g = (c.g * a + (d >> 8 & 0xFF) * ia) / 255, b = (c.b * a + (d >> 16 & 0xFF) * ia) / 255;
    *p = 0xFF000000 | b << 16 | g << 8 | r;
}
void fillRect(int x, int y, int w, int h, Col c) {
    for (int j = y; j < y + h; j++) for (int i = x; i < x + w; i++) blend(i, j, c, c.a);
}
static float cornerCov(int i, int j, int x, int y, int w, int h, int r) {
    float cx = -1, cy = -1;
    if (i < x + r) cx = x + r - 0.5f; else if (i >= x + w - r) cx = x + w - r - 0.5f;
    if (j < y + r) cy = y + r - 0.5f; else if (j >= y + h - r) cy = y + h - r - 0.5f;
    if (cx < 0 || cy < 0) return 1.f;
    float d = sqrtf((i - cx) * (i - cx) + (j - cy) * (j - cy));
    float cov = r - d + 0.5f; return cov < 0 ? 0 : cov > 1 ? 1 : cov;
}
void fillRound(int x, int y, int w, int h, int r, Col c) {
    for (int j = y; j < y + h; j++) for (int i = x; i < x + w; i++) {
        float cov = cornerCov(i, j, x, y, w, h, r); if (cov > 0) blend(i, j, c, (u32)(c.a * cov));
    }
}
void strokeRound(int x, int y, int w, int h, int r, Col c) {
    for (int j = y; j < y + h; j++) for (int i = x; i < x + w; i++) {
        float o = cornerCov(i, j, x, y, w, h, r), in = cornerCov(i, j, x + 1, y + 1, w - 2, h - 2, r - 1);
        if (i < x + 1 || i >= x + w - 1 || j < y + 1 || j >= y + h - 1) in = 0;
        float cov = o - in; if (cov > 0) blend(i, j, c, (u32)(c.a * cov));
    }
}
void fillCircle(float cx, float cy, float r, Col c) {
    for (int j = (int)(cy - r - 1); j <= (int)(cy + r + 1); j++) for (int i = (int)(cx - r - 1); i <= (int)(cx + r + 1); i++) {
        float d = sqrtf((i + .5f - cx) * (i + .5f - cx) + (j + .5f - cy) * (j + .5f - cy));
        float cov = r - d + 0.5f; if (cov > 0) blend(i, j, c, (u32)(c.a * (cov > 1 ? 1 : cov)));
    }
}
void drawLogo(int x, int y) {
    if (!logoImg) return;
    const u8 *p = (const u8 *)logoImg;
    for (int j = 0; j < 112; j++) for (int i = 0; i < 112; i++, p += 4) blend(x + i, y + j, COL(p[0], p[1], p[2], 255), p[3]);
}

void drawWordmark(int x, int y) {
    if (!wordImg) return;
    const u8 *p = (const u8 *)wordImg;
    for (int j = 0; j < WORD_H; j++) for (int i = 0; i < WORD_W; i++, p += 4) blend(x + i, y + j, COL(p[0], p[1], p[2], 255), p[3]);
}

void drawIcon(IconId id, int x, int y) {
    if (id < 0 || id >= ICO_COUNT || !icons[id]) return;
    const u8 *p = (const u8 *)icons[id];
    for (int j = 0; j < ICO_SIZE; j++) for (int i = 0; i < ICO_SIZE; i++, p += 4) blend(x + i, y + j, COL(p[0], p[1], p[2], 255), p[3]);
}

// ---- text
// Decodes one UTF-8 character; a broken or cut-off sequence becomes '?' and never reads past the end.
static u32 nextCp(const char **s) {
    const u8 *p = (const u8 *)*s; u32 c = *p++; int more = 0;
    if (c >= 0xF0) { more = 3; c &= 7; } else if (c >= 0xE0) { more = 2; c &= 15; } else if (c >= 0xC0) { more = 1; c &= 31; }
    else if (c >= 0x80) { *s = (const char *)p; return '?'; }
    for (int i = 0; i < more; i++) {
        if ((p[i] & 0xC0) != 0x80) { *s = (const char *)(p + i); return '?'; }
        c = c << 6 | (p[i] & 63);
    }
    *s = (const char *)(p + more); return c;
}
static Glyph *glyph(Font *F, u32 cp) {
    if (cp < 128) return F->ascii[cp] ? F->ascii[cp] : F->ascii['?'];
    for (int i = 0; i < F->count; i++) if (F->g[i].cp == cp) return &F->g[i];
    return F->ascii['?'];
}
int fontLine(FontId f) { return fonts[f].line; }
int textWidth(FontId f, const char *s) {
    int w = 0; while (*s) { u32 cp = nextCp(&s); if (cp == '\n') break; Glyph *g = glyph(&fonts[f], cp); if (g) w += g->adv; }
    return w;
}
int drawText(FontId f, int x, int y, Col c, const char *s) {
    Font *F = &fonts[f]; int x0 = x;
    while (*s) {
        u32 cp = nextCp(&s); if (cp == '\n') break;
        Glyph *g = glyph(F, cp); if (!g) continue;
        for (int j = 0; j < g->h; j++) {
            const u8 *row = F->atlas + (g->y + j) * F->aw + g->x;
            for (int i = 0; i < g->w; i++) if (row[i]) blend(x + g->ox + i, y + g->oy + j, c, (u32)row[i] * c.a / 255);
        }
        x += g->adv;
    }
    return x - x0;
}
// Word-wraps s into lines of at most maxW pixels; draws at most maxLines (the last one gets "...") if draw.
static int wrapText(FontId f, int x, int y, int maxW, Col c, const char *s, int maxLines, bool draw) {
    int lines = 0; char line[512];
    while (*s) {
        // take words until the line is full or a newline
        int len = 0, lastSpace = -1; const char *p = s;
        while (*p && *p != '\n' && len < (int)sizeof line - 1) {
            line[len] = *p; line[len + 1] = 0;
            if (*p == ' ') lastSpace = len;
            if (textWidth(f, line) > maxW && lastSpace > 0) { len = lastSpace; p = s + lastSpace + 1; goto out; }
            len++; p++;
        }
        if (*p == '\n') p++;
    out:
        line[len] = 0; lines++;
        if (draw) {
            if (lines == maxLines && *p) {   // out of room: end this line with an ellipsis
                while (len > 0 && textWidth(f, line) + textWidth(f, "...") > maxW) line[--len] = 0;
                strcat(line, "...");
            }
            drawText(f, x, y, c, line);
            if (lines == maxLines) return lines;
        }
        y += fonts[f].line; s = p;
    }
    return lines;
}
int drawTextWrap(FontId f, int x, int y, int maxW, Col c, const char *s) { return wrapText(f, x, y, maxW, c, s, 1 << 30, true) * fonts[f].line; }
int drawTextWrapN(FontId f, int x, int y, int maxW, Col c, const char *s, int maxLines) { return wrapText(f, x, y, maxW, c, s, maxLines, true); }
int wrapLines(FontId f, int maxW, const char *s) { return wrapText(f, 0, 0, maxW, C_TEXT, s, 1 << 30, false); }
// Ink box of a string (pixels relative to the pen position at the top of the line).
static void inkBox(FontId f, const char *s, int *x0, int *x1, int *y0, int *y1) {
    int pen = 0; *x0 = *y0 = 1 << 20; *x1 = *y1 = -(1 << 20);
    while (*s) {
        Glyph *g = glyph(&fonts[f], nextCp(&s)); if (!g) continue;
        if (g->w && g->h) {
            if (pen + g->ox < *x0) *x0 = pen + g->ox;
            if (pen + g->ox + g->w > *x1) *x1 = pen + g->ox + g->w;
            if (g->oy < *y0) *y0 = g->oy;
            if (g->oy + g->h > *y1) *y1 = g->oy + g->h;
        }
        pen += g->adv;
    }
    if (*x1 < *x0) *x0 = *x1 = *y0 = *y1 = 0;
}
// ---- controller buttons. A hint shows the Switch button as a filled disc with its letter and, beside it, the
// button in the same place on a PlayStation pad as an outline (such a pad reports the Switch's button names, so
// the app cannot tell which one is in use): A = circle, B = cross, X = triangle, Y = square, L / R = L1 / R1,
// + = OPTIONS, - = SHARE.
// Smooth strokes: every pixel takes the coverage of the nearest of the n segments { x0, y0, x1, y1 }.
static void strokeSegs(const float (*s)[4], int n, float thick, Col c) {
    float x0 = 1e9f, y0 = 1e9f, x1 = -1e9f, y1 = -1e9f;
    for (int k = 0; k < n; k++) for (int e = 0; e < 4; e += 2) {
        if (s[k][e] < x0) x0 = s[k][e];
        if (s[k][e] > x1) x1 = s[k][e];
        if (s[k][e + 1] < y0) y0 = s[k][e + 1];
        if (s[k][e + 1] > y1) y1 = s[k][e + 1];
    }
    for (int j = (int)(y0 - thick - 1); j <= (int)(y1 + thick + 1); j++) for (int i = (int)(x0 - thick - 1); i <= (int)(x1 + thick + 1); i++) {
        float px = i + .5f, py = j + .5f, best = 1e9f;
        for (int k = 0; k < n; k++) {
            float ax = s[k][0], ay = s[k][1], bx = s[k][2] - ax, by = s[k][3] - ay, len = bx * bx + by * by;
            float t = len > 0 ? ((px - ax) * bx + (py - ay) * by) / len : 0; t = t < 0 ? 0 : t > 1 ? 1 : t;
            float dx = px - (ax + t * bx), dy = py - (ay + t * by), d = sqrtf(dx * dx + dy * dy);
            if (d < best) best = d;
        }
        float cov = thick / 2 - best + 0.5f; if (cov > 0) blend(i, j, c, (u32)(c.a * (cov > 1 ? 1 : cov)));
    }
}
static void strokeCircle(float cx, float cy, float r, float thick, Col c) {
    for (int j = (int)(cy - r - thick - 1); j <= (int)(cy + r + thick + 1); j++) for (int i = (int)(cx - r - thick - 1); i <= (int)(cx + r + thick + 1); i++) {
        float d = fabsf(sqrtf((i + .5f - cx) * (i + .5f - cx) + (j + .5f - cy) * (j + .5f - cy)) - r);
        float cov = thick / 2 - d + 0.5f; if (cov > 0) blend(i, j, c, (u32)(c.a * (cov > 1 ? 1 : cov)));
    }
}
typedef enum { PS_NONE, PS_CIRCLE, PS_CROSS, PS_TRIANGLE, PS_SQUARE, PS_TEXT } PsKind;
static PsKind psOf(const char *letter, const char **text) {
    *text = NULL;
    if (!strcmp(letter, "A")) return PS_CIRCLE;
    if (!strcmp(letter, "B")) return PS_CROSS;
    if (!strcmp(letter, "X")) return PS_TRIANGLE;
    if (!strcmp(letter, "Y")) return PS_SQUARE;
    if (!strcmp(letter, "L")) { *text = "L1"; return PS_TEXT; }
    if (!strcmp(letter, "R")) { *text = "R1"; return PS_TEXT; }
    if (!strcmp(letter, "+")) { *text = "OPTIONS"; return PS_TEXT; }
    if (!strcmp(letter, "\xE2\x88\x92")) { *text = "SHARE"; return PS_TEXT; }
    return PS_NONE;
}
// How a hint is drawn: the disc's radius, the label's font, and whether the long PlayStation names (OPTIONS,
// SHARE) are shown. The footer steps down through these when it has many hints to fit.
typedef struct { int r; FontId label; bool longNames; } BtnStyle;
static const BtnStyle BTN_NORMAL = { 15, F_BODY, true }, BTN_SMALL = { 13, F_SMALL, true }, BTN_TIGHT = { 13, F_SMALL, false };
#define BTN_PAIR_GAP 4
static int psWidth(const char *letter, BtnStyle st) {   // 0 = no PlayStation symbol for this button
    const char *text; PsKind k = psOf(letter, &text);
    if (k == PS_NONE) return 0;
    if (k != PS_TEXT) return 2 * st.r;
    if (strlen(text) > 2 && !st.longNames) return 0;
    int w = textWidth(F_SMALL, text) + 16; return w < 2 * st.r ? 2 * st.r : w;
}
static int labelGap(BtnStyle st) { return st.r >= 15 ? 10 : 8; }
static int buttonW(const char *letter, const char *label, BtnStyle st) {
    int ps = psWidth(letter, st);
    return 2 * st.r + (ps ? BTN_PAIR_GAP + ps : 0) + labelGap(st) + textWidth(st.label, label);
}
int buttonWidth(const char *letter, const char *label) { return buttonW(letter, label, BTN_NORMAL); }
// The Switch button with its letter centred on the disc, then the PlayStation button, then the label. Both are
// centred on the label's capital letters so everything sits on the same line. y = top of the label's line.
static void button(int x, int y, const char *letter, const char *label, BtnStyle st, Col disc, Col ink, Col text) {
    int hx0, hx1, hy0, hy1; inkBox(st.label, "H", &hx0, &hx1, &hy0, &hy1);
    float r = st.r, cy = y + (hy0 + hy1) / 2.0f, cx = x + r;
    fillCircle(cx, cy, r, disc);
    int lx0, lx1, ly0, ly1; inkBox(F_BOLD, letter, &lx0, &lx1, &ly0, &ly1);
    drawText(F_BOLD, (int)(cx - (lx0 + lx1) / 2.0f + 0.5f), (int)(cy - (ly0 + ly1) / 2.0f + 0.5f), ink, letter);
    x += 2 * st.r;
    int ps = psWidth(letter, st);
    if (ps) {
        const char *name; PsKind k = psOf(letter, &name);
        x += BTN_PAIR_GAP;
        Col edge = text; edge.a = 170;
        float px = x + ps / 2.0f, s = r * 0.42f;
        if (k == PS_TEXT) {
            strokeRound(x, (int)(cy - r + 0.5f), ps, 2 * st.r, st.r, edge);
            int tx0, tx1, ty0, ty1; inkBox(F_SMALL, name, &tx0, &tx1, &ty0, &ty1);
            drawText(F_SMALL, (int)(px - (tx0 + tx1) / 2.0f + 0.5f), (int)(cy - (ty0 + ty1) / 2.0f + 0.5f), text, name);
        } else {
            strokeCircle(px, cy, r - 0.75f, 1.5f, edge);
            if (k == PS_CIRCLE) strokeCircle(px, cy, s * 1.05f, 2, text);
            else if (k == PS_CROSS) {
                float q = s * 0.95f, v[2][4] = { { px - q, cy - q, px + q, cy + q }, { px - q, cy + q, px + q, cy - q } };
                strokeSegs(v, 2, 2, text);
            } else if (k == PS_SQUARE) {
                float q = s * 0.92f, v[4][4] = { { px - q, cy - q, px + q, cy - q }, { px + q, cy - q, px + q, cy + q },
                                                 { px + q, cy + q, px - q, cy + q }, { px - q, cy + q, px - q, cy - q } };
                strokeSegs(v, 4, 2, text);
            } else {   // triangle, nudged up so it looks centred
                float w = s * 1.12f, up = s * 1.2f, dn = s * 0.74f;
                float v[3][4] = { { px, cy - up, px + w, cy + dn }, { px + w, cy + dn, px - w, cy + dn }, { px - w, cy + dn, px, cy - up } };
                strokeSegs(v, 3, 2, text);
            }
        }
        x += ps;
    }
    drawText(st.label, x + labelGap(st), y, text, label);
}
void drawButton(int x, int y, const char *letter, const char *label, int *outW) {
    button(x, y, letter, label, BTN_NORMAL, C_TEXT, RGBA(T_CARD, 255), C_TEXT);
    if (outW) *outW = buttonWidth(letter, label);
}
// The footer: a darker strip along the bottom with the button hints spaced evenly and centred. With many hints
// it first moves them closer, then draws them smaller, and as a last step leaves out the long PlayStation names.
void drawHintBar(const char *const *letters, const char *const *labels, int n) {
    const int top = 646, room = SCR_W - 32;
    fillRect(0, top, SCR_W, SCR_H - top, C_FOOTER);
    fillRect(0, top, SCR_W, 1, RGBA(T_CREAM, 70));
    const BtnStyle styles[3] = { BTN_NORMAL, BTN_SMALL, BTN_TIGHT }; const int minGap[3] = { 20, 12, 8 };
    BtnStyle st = BTN_NORMAL; int total = 0;
    for (int k = 0; k < 3; k++) {
        st = styles[k]; total = 0;
        for (int i = 0; i < n; i++) total += buttonW(letters[i], labels[i], st);
        if (total + minGap[k] * (n - 1) <= room) break;
    }
    int gap = 48;
    if (n > 1 && total + gap * (n - 1) > room) { gap = (room - total) / (n - 1); if (gap < 6) gap = 6; }
    total += gap * (n - 1);
    int x = (SCR_W - total) / 2, y = top + (SCR_H - top) / 2 - fontLine(st.label) / 2;
    for (int i = 0; i < n; i++) { button(x, y, letters[i], labels[i], st, C_PAGE, C_BTN_INK, C_PAGE); x += buttonW(letters[i], labels[i], st) + gap; }
}
