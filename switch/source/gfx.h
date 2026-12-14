#pragma once
#include <switch.h>

#define SCR_W 1280
#define SCR_H 720

typedef struct { u8 r, g, b, a; } Col;
#define COL(r, g, b, a) ((Col){ (r), (g), (b), (a) })
// ---- the theme: Team Cherry's cherry red and cream. A red page; cream cards with dark ink on them.
// (art/make_art.cs draws the pictures in the same colours, and pc/CherrySync.cs has them in its Theme class.)
#define RGBA(...) ((Col){ __VA_ARGS__ })
#define T_CHERRY 222, 6, 40      /* the page and the accents */
#define T_CREAM  255, 246, 226   /* text on the page */
#define T_CARD   255, 250, 238   /* cards, rows and dialogs */
#define T_INK    62, 14, 22      /* text on cards */
// on cards
#define C_TEXT      RGBA(T_INK, 255)
#define C_DIM       RGBA(T_INK, 165)
#define C_FAINT     RGBA(T_INK, 85)
#define C_INK(a)    RGBA(T_INK, (a))        /* hairlines and discs on a card */
#define C_ACCENT    RGBA(T_CHERRY, 255)
#define C_ACC(a)    RGBA(T_CHERRY, (a))
#define C_ON_ACC    RGBA(T_CREAM, 255)      /* text on an accent or chip fill */
#define C_PANEL(a)  RGBA(T_CARD, 255)       /* a card (solid: cream must not turn pink over the red page) */
#define C_ROW_SEL   RGBA(255, 255, 255, 255)
#define C_DIALOG    RGBA(255, 253, 246, 255)
#define C_SCRIM     RGBA(70, 0, 12, 165)    /* the veil behind a dialog */
#define C_CHIP      RGBA(128, 100, 94, 255)
#define C_GOOD      RGBA(14, 128, 66, 255)
#define C_WARN      RGBA(200, 0, 32, 255)
#define C_WARN_SOFT RGBA(190, 0, 30, 255)
// on the page
#define C_PAGE      RGBA(T_CREAM, 255)
#define C_PAGE_DIM  RGBA(T_CREAM, 205)
#define C_PAGE_LINE RGBA(T_CREAM, 120)
#define C_FOOTER    RGBA(110, 0, 18, 110)   /* the strip behind the button hints */
#define C_BTN_INK   RGBA(170, 0, 28, 255)   /* the letter on a cream button */

typedef enum { F_TITLE, F_HEAD, F_BIG, F_BODY, F_BOLD, F_SMALL, F_COUNT } FontId;

bool gfxInit(void);
void gfxExit(void);
void gfxBegin(void);   // draws the background into the back buffer
void gfxPresent(void); // copies the back buffer to the screen

void fillRect(int x, int y, int w, int h, Col c);
void fillRound(int x, int y, int w, int h, int r, Col c);
void strokeRound(int x, int y, int w, int h, int r, Col c);
void fillCircle(float cx, float cy, float r, Col c);
void drawLogo(int x, int y);       // the cherry, 112x112
#define WORD_W 520
#define WORD_H 100
void drawWordmark(int x, int y);   // "cherry sync!" with the cherry, WORD_W x WORD_H
typedef enum { ICO_MASK, ICO_ROSARY, ICO_SHARD, ICO_GEO, ICO_ESSENCE, ICO_COUNT } IconId;   // rosary + shard: Silksong; geo + essence: Hollow Knight
#define ICO_SIZE 24
void drawIcon(IconId id, int x, int y);   // 24x24 stat icon
int  textWidth(FontId f, const char *s);
int  fontLine(FontId f);
int  drawText(FontId f, int x, int y, Col c, const char *s);             // y = top of line; returns width
int  drawTextWrap(FontId f, int x, int y, int maxW, Col c, const char *s); // returns height used
int  drawTextWrapN(FontId f, int x, int y, int maxW, Col c, const char *s, int maxLines); // returns lines drawn
int  wrapLines(FontId f, int maxW, const char *s);                          // lines needed
void drawButton(int x, int y, const char *letter, const char *label, int *outW); // (A) (PlayStation symbol) label; y = top of the label line (on a card)
int  buttonWidth(const char *letter, const char *label);
void drawHintBar(const char *const *letters, const char *const *labels, int n);  // centred footer of button hints
