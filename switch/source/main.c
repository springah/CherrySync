// CherrySync - sync the Hollow Knight: Silksong save between this Switch and a PC over Wi-Fi.
// The PC companion (CherrySync.exe) converts formats and merges achievements; this app reads and
// writes the save, keeps backups on the SD card, and talks to the PC.
#include <switch.h>
#include <stdio.h>
#include <stdarg.h>
#include <stdlib.h>
#include <string.h>
#include <dirent.h>
#include <errno.h>
#include <time.h>
#include <math.h>
#include <unistd.h>
#include <fcntl.h>
#include <poll.h>
#include <sys/stat.h>
#include <sys/socket.h>
#include <sys/time.h>
#include <netinet/in.h>
#include <arpa/inet.h>
#include "gfx.h"

#define PORT 47810
#define MAGIC 0x59534B53u /* "SKSY" */
// Every request's payload starts with the game's ID. The four that move a save (push, pull, pull backup,
// restore on PC) follow it with two more bytes: the slot to copy from and the slot to copy it into.
#define CMD_HELLO 11
#define CMD_PUSH 12
#define CMD_PULL 13
#define CMD_LIST_BACKUPS 14  /* PC backups list */
#define CMD_PULL_BACKUP 15   /* a PC backup, converted for this Switch */
#define CMD_RESTORE_PC 16    /* put a PC backup back on the PC */
#define CONFIG_PATH "sdmc:/config/cherrysync/pc.txt"   /* the last PC used: its address, then its hardware address */
#ifndef WOL_PORT
#define WOL_PORT 9           /* where the wake-up signal is sent */
#endif
#define WAKE_WAIT_S 30       /* how long to wait for a PC that was sent the wake-up signal */
#define KEEP_BACKUPS 30
#define MAX_USERS 8

// The games. id is what the PC app knows the game by; backups is the game's folder on the SD card
// (Silksong's is the top folder, where its backups always were).
typedef struct { u8 id; u64 tid; const char *name, *backups, *areasFile, *stat3Key; bool areaFromMapZone; IconId moneyIcon, stat3Icon; } Game;
#define GAME_COUNT 2
static const Game GAMES[GAME_COUNT] = {
    { 0, 0x010013C00E930000ULL, "Silksong",      "sdmc:/switch/CherrySync/backups",               "romfs:/areas.txt",    "\"ShellShards\":", false, ICO_ROSARY, ICO_SHARD   },
    { 1, 0x0100633007D48000ULL, "Hollow Knight", "sdmc:/switch/CherrySync/backups/Hollow Knight", "romfs:/areas_hk.txt", "\"dreamOrbs\":",   true,  ICO_GEO,    ICO_ESSENCE },
};
#define DEFAULT_GAME 1   /* Hollow Knight: the game the app opens on */
static int g_game = DEFAULT_GAME; static bool g_gameHas[GAME_COUNT];   // the game shown; which games have a save on this console
#define GAME (&GAMES[g_game])

// ================================================================ byte buffer / archive
typedef struct { u8 *p; size_t len, cap; } Buf;
static void bufReserve(Buf *b, size_t add) {
    if (b->len + add <= b->cap) return;
    size_t c = b->cap ? b->cap : 65536;
    while (c < b->len + add) c *= 2;
    u8 *np = realloc(b->p, c); if (!np) abort();
    b->p = np; b->cap = c;
}
static void bufPut(Buf *b, const void *d, size_t n) { bufReserve(b, n); memcpy(b->p + b->len, d, n); b->len += n; }
static void bufU16(Buf *b, u16 v) { bufPut(b, &v, 2); }
static void bufU32(Buf *b, u32 v) { bufPut(b, &v, 4); }
static void bufFree(Buf *b) { free(b->p); b->p = NULL; b->len = b->cap = 0; }

// Archive: u32 count, then per entry u16 nameLen, name, u32 size, data.
typedef struct { char name[256]; const u8 *data; u32 size; } Entry;
static int archiveParse(const u8 *p, size_t len, Entry **out) {
    if (len < 4) return -1;
    u32 count; memcpy(&count, p, 4); size_t o = 4;
    if (count > 4096) return -1;
    Entry *e = calloc(count ? count : 1, sizeof(Entry));
    for (u32 i = 0; i < count; i++) {
        u16 nl; u32 sz;
        if (o + 2 > len) goto bad;
        memcpy(&nl, p + o, 2); o += 2;
        if (nl == 0 || nl > 255 || o + nl > len) goto bad;
        memcpy(e[i].name, p + o, nl); e[i].name[nl] = 0; o += nl;
        if (o + 4 > len) goto bad;
        memcpy(&sz, p + o, 4); o += 4;
        if (sz > len - o) goto bad;
        e[i].data = p + o; e[i].size = sz; o += sz;
        if (strstr(e[i].name, "..") || e[i].name[0] == '/' || strchr(e[i].name, '\\')) goto bad;
    }
    *out = e; return (int)count;
bad:
    free(e); return -1;
}

// ================================================================ state
// hash: FNV-1a 64 of the save's plain JSON (the PC app sends the same for its saves), 0 = unknown.
typedef struct { bool have; double pct, hours; char ver[24]; char when[24]; char area[40]; unsigned long long hash; int masks, rosaries, shards; } Slot;
// skipFrom..skipTo: bytes left out (the slot number inside the save, so a copy in another slot still counts as the same save).
static unsigned long long fnv64(const u8 *d, size_t n, size_t skipFrom, size_t skipTo) {
    unsigned long long h = 14695981039346656037ULL;
    for (size_t i = 0; i < n; i++) { if (i >= skipFrom && i < skipTo) continue; h ^= d[i]; h *= 1099511628211ULL; }
    return h;
}
static long long secsOf(double hours) { return llround(hours * 3600.0); }
// Exact play time: "28h 24m 13s".
static void fmtPlay(double hours, char *o, size_t n) { long long t = secsOf(hours); snprintf(o, n, "%lldh %02lldm %02llds", t / 3600, t / 60 % 60, t % 60); }
// Same save data? Falls back to equal play time only when a hash is unknown (an older PC app).
static bool sameSave(const Slot *a, const Slot *b) { return (a->hash && b->hash) ? a->hash == b->hash : secsOf(a->hours) == secsOf(b->hours); }
typedef struct { AccountUid uid; char nick[64], safe[64]; } User;
static User g_users[MAX_USERS];
static int g_userCount = 0, g_user = 0;
static Slot g_sw[5], g_pcSlots[5];          // index 1..4
static bool g_swRead = false;
static char g_pcName[160] = "", g_pcWarn[256] = "";
static struct in_addr g_pc; static bool g_havePc = false;
static u8 g_pcMac[6]; static bool g_haveMac = false;   // the PC's hardware address, for the wake-up signal
static u32 g_myIp = 0, g_mask = 0;           // network byte order
static char g_status[1400] = ""; static bool g_statusErr = false;
static PadState pad;
static bool g_mounted = false;

static void setStatus(bool err, const char *fmt, ...) {
    va_list ap; va_start(ap, fmt); vsnprintf(g_status, sizeof g_status, fmt, ap); va_end(ap); g_statusErr = err;
}

// ================================================================ areas
// One table per game in romfs: "Scene<TAB>Region" (exact respawn scene) or "Prefix*<TAB>Region" (longest prefix wins).
// Hollow Knight's table is keyed by the save's mapZone number instead of a scene.
typedef struct { char key[48], region[40]; bool prefix; } AreaRule;
static AreaRule *g_areas[GAME_COUNT]; static int g_areaCount[GAME_COUNT];
static void loadAreas(void) {
    for (int gi = 0; gi < GAME_COUNT; gi++) {
        FILE *f = fopen(GAMES[gi].areasFile, "r"); if (!f) continue;
        char line[160]; int cap = 0;
        while (fgets(line, sizeof line, f)) {
            if (line[0] == '#' || line[0] == '\n') continue;
            char *tab = strchr(line, '\t'); if (!tab) continue;
            *tab = 0; char *reg = tab + 1; reg[strcspn(reg, "\r\n")] = 0;
            if (g_areaCount[gi] == cap) { cap = cap ? cap * 2 : 128; g_areas[gi] = realloc(g_areas[gi], cap * sizeof(AreaRule)); }
            AreaRule *a = &g_areas[gi][g_areaCount[gi]++]; size_t kl = strlen(line);
            a->prefix = kl && line[kl - 1] == '*'; if (a->prefix) line[kl - 1] = 0;
            snprintf(a->key, sizeof a->key, "%s", line); snprintf(a->region, sizeof a->region, "%s", reg);
        }
        fclose(f);
    }
}
// Region of a respawn scene, else the save's currentArea code made readable ("BONE_FOREST" -> "Bone Forest").
static void areaName(const char *scene, const char *code, char *out, size_t n) {
    out[0] = 0; size_t best = 0;
    for (int i = 0; i < g_areaCount[g_game] && scene[0]; i++) {
        AreaRule *a = &g_areas[g_game][i];
        if (!a->prefix && !strcmp(a->key, scene)) { snprintf(out, n, "%s", a->region); return; }
        size_t kl = strlen(a->key);
        if (a->prefix && kl > best && !strncmp(scene, a->key, kl)) { best = kl; snprintf(out, n, "%s", a->region); }
    }
    if (out[0] || !code[0]) return;
    size_t k = 0; bool up = true;
    for (const char *c = code; *c && k < n - 1; c++) {
        if (*c == '_') { out[k++] = ' '; up = true; continue; }
        out[k++] = up ? *c : (*c >= 'A' && *c <= 'Z' ? *c + 32 : *c); up = false;
    }
    out[k] = 0;
}
// Where a backed-up save is right now, e.g. "Now in Switch slot 1 and PC slot 3" / "Now in Switch slot 1  ·  not on the PC" /
// "Not on the Switch or the PC now". sw / pc: the four current slots of each side (pc = NULL when not connected).
// *gone is set when no slot holds it any more, i.e. this backup is the only copy.
static int holderSlot(const Slot *b, const Slot *slots) {   // which of the four slots holds this same save (0 = none)
    for (int k = 1; slots && k <= 4; k++) if (slots[k].have && sameSave(b, &slots[k])) return k;
    return 0;
}
static void whereText(const Slot *b, const Slot *sw, const Slot *pc, char *o, size_t n, bool *gone) {
    int a = holderSlot(b, sw), c = holderSlot(b, pc); *gone = !a && !c;
    if (!pc) { if (a) snprintf(o, n, "Now in Switch slot %d", a); else snprintf(o, n, "Not on the Switch now"); }
    else if (a && c) snprintf(o, n, "Now in Switch slot %d and PC slot %d", a, c);
    else if (a) snprintf(o, n, "Now in Switch slot %d  \xC2\xB7  not on the PC", a);
    else if (c) snprintf(o, n, "Now in PC slot %d  \xC2\xB7  not on the Switch", c);
    else snprintf(o, n, "Not on the Switch or the PC now");
}
// "[mask] 6   [currency] 40   [third stat] 17" on one line, with the current game's icons; draw=false only measures. Returns the width.
static int drawStats(int x, int y, const Slot *b, bool draw) {
    const int v[3] = { b->masks, b->rosaries, b->shards }; const IconId ic[3] = { ICO_MASK, GAME->moneyIcon, GAME->stat3Icon };
    int w = 0;
    for (int i = 0; i < 3; i++) {
        char t[16]; snprintf(t, sizeof t, "%d", v[i]);
        if (draw) { drawIcon(ic[i], x + w, y + 1); drawText(F_SMALL, x + w + ICO_SIZE + 6, y, C_TEXT, t); }
        w += ICO_SIZE + 6 + textWidth(F_SMALL, t) + (i < 2 ? 22 : 0);
    }
    return w;
}
// One side's card: all four slots, one row each (empty ones included), so it is clear where a copy can go.
// Each save is tagged with where its twin is on the other side ("SAME AS PC SLOT 3") or that it has none
// ("ONLY ON SWITCH"); tagOther = the other side's name, NULL = no tags (PC not connected).
#define CARD_ROW 72
static void drawCard(int x, int y, int w, int h, const char *title, const char *sub, Slot *mine, Slot *other, const char *self, const char *tagOther, const char *empty) {
    fillRound(x, y, w, h, 18, C_PANEL(200));
    strokeRound(x, y, w, h, 18, C_INK(60));
    fillRect(x + 28, y + 58, w - 56, 1, C_ACC(140));
    drawText(F_HEAD, x + 28, y + 16, C_TEXT, title);
    if (sub && *sub) { int sw = textWidth(F_SMALL, sub); drawText(F_SMALL, x + w - 28 - sw, y + 22, C_DIM, sub); }
    bool any = false; for (int s = 1; s <= 4; s++) any |= mine[s].have;
    if (!any) { drawTextWrap(F_BODY, x + 28, y + 86, w - 56, C_DIM, empty); return; }
    // The tag's wording: the longest of three forms that fits on EVERY row, so the whole card reads the same way.
    const int tx = x + 168, avail = x + w - 24 - tx; int form = 0;
    char tags[5][3][48]; int twin[5] = {0};
    for (int s = 1; s <= 4 && tagOther; s++) {
        if (!mine[s].have) continue;
        twin[s] = holderSlot(&mine[s], other);
        if (twin[s]) { snprintf(tags[s][0], 48, "SAME AS %s SLOT %d", tagOther, twin[s]); snprintf(tags[s][1], 48, "= %s SLOT %d", tagOther, twin[s]); snprintf(tags[s][2], 48, "= %s %d", tagOther, twin[s]); }
        else { snprintf(tags[s][0], 48, "ONLY ON %s", self); snprintf(tags[s][1], 48, "ONLY ON %s", self); snprintf(tags[s][2], 48, "ONLY HERE"); }
        int room = avail - drawStats(0, 0, &mine[s], false) - 14;
        while (twin[s] && form < 2 && textWidth(F_SMALL, tags[s][form]) + 24 > room) form++;
    }
    for (int s = 1; s <= 4; s++) {
        int ry = y + 64 + (s - 1) * CARD_ROW; const Slot *m = &mine[s]; char b[128];
        if (s > 1) fillRect(x + 28, ry - 2, w - 56, 1, C_INK(22));
        // slot number in a small disc
        fillCircle(x + 42, ry + 34, 15, m->have ? C_INK(46) : C_INK(20));
        snprintf(b, sizeof b, "%d", s); drawText(F_BOLD, x + 42 - textWidth(F_BOLD, b) / 2, ry + 18, m->have ? C_TEXT : C_DIM, b);
        if (!m->have) { drawText(F_BODY, x + 72, ry + 18, C_FAINT, "Empty"); continue; }
        snprintf(b, sizeof b, "%.0f%%", m->pct); drawText(F_BIG, x + 70, ry + 6, C_TEXT, b);
        // play time and area (smaller type when the area's name is long)
        char pt[32]; fmtPlay(m->hours, pt, sizeof pt);
        snprintf(b, sizeof b, "%s%s%s", pt, m->area[0] ? "  \xC2\xB7  " : "", m->area);
        if (textWidth(F_BODY, b) <= avail) drawText(F_BODY, tx, ry + 4, C_TEXT, b); else drawText(F_SMALL, tx, ry + 7, C_TEXT, b);
        // what the save holds, then where its twin is
        int statW = drawStats(tx, ry + 35, m, true);
        if (!tagOther) continue;
        int f = twin[s] ? form : 0;   // a save with no twin words its own tag as fully as its row allows
        while (!twin[s] && f < 2 && textWidth(F_SMALL, tags[s][f]) + 24 > avail - statW - 14) f++;
        const char *t = tags[s][f]; int tw = textWidth(F_SMALL, t), px = x + w - 24 - tw - 24;
        if (tw + 24 > avail - statW - 14) continue;
        if (twin[s]) strokeRound(px, ry + 35, tw + 24, 28, 14, C_INK(110)); else fillRound(px, ry + 35, tw + 24, 28, 14, C_ACCENT);
        drawText(F_SMALL, px + 12, ry + 37, twin[s] ? C_DIM : C_ON_ACC, t);
    }
}

static int otherGame(void) {   // the other game, if this console has a save for it; else -1
    for (int i = 1; i < GAME_COUNT; i++) { int gi = (g_game + i) % GAME_COUNT; if (g_gameHas[gi]) return gi; }
    return -1;
}
static void drawHints(void) {
    const char *l[8] = { "A", "Y", "X", "\xE2\x88\x92", "L" }, *t[8] = { "Send to PC", "Get from PC", "Refresh", "PC address", "Backups" };
    int n = 5;
    if (g_userCount > 1) { l[n] = "R"; t[n++] = "Switch user"; }
    if (otherGame() >= 0) { l[n] = "B"; t[n++] = GAMES[otherGame()].name; }
    l[n] = "+"; t[n++] = "Exit";
    drawHintBar(l, t, n);
}

static void drawScreen(void) {
    gfxBegin();
    drawWordmark(44, 20);
    char sub[96]; snprintf(sub, sizeof sub, "%s  \xC2\xB7  Switch \xE2\x86\x94 PC save sync", g_game == 0 ? "Hollow Knight: Silksong" : GAME->name);
    drawText(F_BODY, 150, 118, C_PAGE_DIM, sub);
    char me[64]; snprintf(me, sizeof me, "This Switch: %s", g_myIp ? inet_ntoa((struct in_addr){ g_myIp }) : "no Wi-Fi");
    drawText(F_SMALL, SCR_W - 56 - textWidth(F_SMALL, me), 58, C_PAGE_DIM, me);
    fillRect(56, 160, SCR_W - 112, 1, C_PAGE_LINE);   // divider with a small knot
    fillCircle(SCR_W / 2, 160.5f, 4, C_PAGE);

    char swSub[96]; snprintf(swSub, sizeof swSub, "%s", g_userCount ? g_users[g_user].nick : "");
    drawCard(56, 176, 560, 356, "SWITCH", swSub, g_sw, g_pcSlots, "SWITCH", g_havePc ? "PC" : NULL, g_swRead ? "No save slots yet." : "Could not read the save.");
    char noPc[80]; snprintf(noPc, sizeof noPc, "No %s save on the PC yet.", GAME->name);
    drawCard(664, 176, 560, 356, "PC", g_havePc ? g_pcName : "not connected", g_pcSlots, g_sw, "PC", "SWITCH",
             g_havePc ? noPc : "Open CherrySync on the PC, then press X. Or press \xE2\x88\x92 to type its address.");

    const char *msg = g_status[0] ? g_status : g_pcWarn;
    if (*msg) {
        bool err = g_status[0] ? g_statusErr : true;
        fillRound(56, 540, SCR_W - 112, 104, 14, C_PANEL(215));
        fillRound(56, 540, 6, 104, 3, err ? C_ACCENT : C_TEXT);
        Col c = err ? C_WARN_SOFT : C_TEXT;   // long messages switch to the small font so they fit the box
        if (wrapLines(F_BODY, SCR_W - 160, msg) <= 3) drawTextWrapN(F_BODY, 80, 548, SCR_W - 160, c, msg, 3);
        else drawTextWrapN(F_SMALL, 80, 543, SCR_W - 160, c, msg, 4);
    }
    drawHints();
}

static void overlay(const char *title, const char *body, bool askConfirm) {
    drawScreen();
    fillRect(0, 0, SCR_W, SCR_H, C_SCRIM);
    int w = 760, h = askConfirm ? 330 : 190, x = (SCR_W - w) / 2, y = (SCR_H - h) / 2 - 20;
    fillRound(x, y, w, h, 22, C_DIALOG);
    strokeRound(x, y, w, h, 22, C_ACC(200));
    drawText(F_HEAD, x + 36, y + 30, C_TEXT, title);
    fillRect(x + 36, y + 74, w - 72, 1, C_ACC(160));
    drawTextWrap(F_BODY, x + 36, y + 92, w - 72, C_TEXT, body);
    if (askConfirm) {   // buttons centred along the bottom of the dialog
        int bw = buttonWidth("A", "Confirm") + 48 + buttonWidth("B", "Cancel"), bx = x + (w - bw) / 2, by = y + h - 58;
        fillRect(x + 36, by - 16, w - 72, 1, C_INK(40));
        drawButton(bx, by, "A", "Confirm", NULL); drawButton(bx + buttonWidth("A", "Confirm") + 48, by, "B", "Cancel", NULL);
    }
    gfxPresent();
}

static u64 waitButtons(u64 mask) {
    while (appletMainLoop()) {
        padUpdate(&pad);
        u64 k = padGetButtonsDown(&pad);
        if (k & mask) return k;
        svcSleepThread(16000000);
    }
    return HidNpadButton_Plus;
}

// ================================================================ save access
static Result mountSave(void) {
    if (g_mounted) return 0;
    if (g_userCount == 0) return MAKERESULT(Module_Libnx, LibnxError_NotFound);
    FsFileSystem fs;
    Result rc = fsOpen_SaveData(&fs, GAME->tid, g_users[g_user].uid);
    if (R_FAILED(rc)) return rc;
    if (fsdevMountDevice("save", fs) == -1) { fsFsClose(&fs); return MAKERESULT(Module_Libnx, LibnxError_NotFound); }
    g_mounted = true; return 0;
}
static void unmountSave(void) { if (g_mounted) { fsdevUnmountDevice("save"); g_mounted = false; } }

static void findUsers(void) {   // the profiles that have a save for the current game
    AccountUid uids[MAX_USERS]; s32 n = 0;
    g_userCount = 0; g_user = 0;
    if (R_FAILED(accountListAllUsers(uids, MAX_USERS, &n))) return;
    for (s32 i = 0; i < n && g_userCount < MAX_USERS; i++) {
        FsFileSystem fs;
        if (R_FAILED(fsOpen_SaveData(&fs, GAME->tid, uids[i]))) continue;
        fsFsClose(&fs);
        User *u = &g_users[g_userCount++];
        u->uid = uids[i]; strcpy(u->nick, "?");
        AccountProfile prof; AccountProfileBase base;
        if (R_SUCCEEDED(accountGetProfile(&prof, uids[i]))) {
            if (R_SUCCEEDED(accountProfileGet(&prof, NULL, &base))) snprintf(u->nick, sizeof u->nick, "%s", base.nickname);
            accountProfileClose(&prof);
        }
        // a copy that is safe in a folder name (FAT forbids \ / : * ? " < > |)
        int k = 0; for (const char *c = u->nick; *c && k < 63; c++) u->safe[k++] = (strchr("\\/:*?\"<>|", *c) || (u8)*c < 32) ? '_' : *c;
        u->safe[k] = 0; if (!k) strcpy(u->safe, "user");
    }
}

static bool readFile(const char *path, Buf *out) {
    FILE *f = fopen(path, "rb"); if (!f) return false;
    u8 tmp[16384]; size_t n;
    while ((n = fread(tmp, 1, sizeof tmp, f)) > 0) bufPut(out, tmp, n);
    bool ok = !ferror(f); fclose(f); return ok;
}
// root is "save:" or a folder; rel is the path inside it ("" for the top).
static int packDir(const char *root, const char *rel, Buf *ar, u32 *count) {
    char path[768];
    if (rel[0] || root[strlen(root) - 1] == ':') snprintf(path, sizeof path, "%s/%s", root, rel); else snprintf(path, sizeof path, "%s", root);
    DIR *d = opendir(path); if (!d) return -1;
    struct dirent *de; int rc = 0;
    while ((de = readdir(d))) {
        if (!strcmp(de->d_name, ".") || !strcmp(de->d_name, "..")) continue;
        char r[512]; snprintf(r, sizeof r, "%s%s%s", rel, rel[0] ? "/" : "", de->d_name);
        char full[900]; snprintf(full, sizeof full, "%s/%s", root, r);
        struct stat st;
        if (stat(full, &st) == 0 && S_ISDIR(st.st_mode)) { if (packDir(root, r, ar, count) != 0) rc = -1; continue; }
        Buf data = {0};
        if (!readFile(full, &data)) { rc = -1; bufFree(&data); continue; }
        u16 nl = (u16)strlen(r);
        bufU16(ar, nl); bufPut(ar, r, nl); bufU32(ar, (u32)data.len); bufPut(ar, data.p, data.len);
        bufFree(&data); (*count)++;
    }
    closedir(d); return rc;
}
// Reads the whole save into an archive; fails if any file could not be read.
static bool packFolder(const char *root, Buf *ar) {
    ar->len = 0; bufU32(ar, 0);
    u32 count = 0;
    if (packDir(root, "", ar, &count) != 0) return false;
    memcpy(ar->p, &count, 4);
    return count > 0;
}
static bool packSave(Buf *ar) { return packFolder("save:", ar); }

static void mkdirs(const char *path) {
    char tmp[800]; snprintf(tmp, sizeof tmp, "%s", path);
    char *start = strchr(tmp, '/'); if (!start) return;
    for (char *p = start + 1; *p; p++) if (*p == '/') { *p = 0; mkdir(tmp, 0777); *p = '/'; }
}
static bool writeFile(const char *path, const u8 *d, size_t n) {
    mkdirs(path);
    FILE *f = fopen(path, "wb"); if (!f) return false;
    bool ok = fwrite(d, 1, n, f) == n;
    if (fclose(f) != 0) ok = false;
    return ok;
}

static void localStamp(char *o, size_t n) {
    u64 now = 0; TimeCalendarTime ct = {0}; TimeCalendarAdditionalInfo ai;
    if (R_SUCCEEDED(timeGetCurrentTime(TimeType_UserSystemClock, &now)) && R_SUCCEEDED(timeToCalendarTimeWithMyRule(now, &ct, &ai)))
        snprintf(o, n, "%04d-%02d-%02d_%02d-%02d-%02d", ct.year, ct.month, ct.day, ct.hour, ct.minute, ct.second);
    else { time_t t = time(NULL); strftime(o, n, "%Y-%m-%d_%H-%M-%S", gmtime(&t)); }
}

static int cmpStr(const void *a, const void *b) { return strcmp(*(char *const *)a, *(char *const *)b); }
static void removeTree(const char *path) {
    DIR *d = opendir(path);
    if (d) {
        struct dirent *de;
        while ((de = readdir(d))) {
            if (!strcmp(de->d_name, ".") || !strcmp(de->d_name, "..")) continue;
            char p[900]; snprintf(p, sizeof p, "%s/%s", path, de->d_name);
            struct stat st; if (stat(p, &st) == 0 && S_ISDIR(st.st_mode)) removeTree(p); else remove(p);
        }
        closedir(d);
    }
    rmdir(path);
}
// A backup folder made by CherrySync: "YYYY-MM-DD_HH-MM-SS <nick> <what>". Anything else in the backups folder
// (such as another game's subfolder) is never listed, pruned or deleted.
static bool isBackupName(const char *nm) { return strlen(nm) >= 21 && nm[0] >= '0' && nm[0] <= '9' && nm[4] == '-' && nm[10] == '_'; }
static void pruneBackups(void) {  // keep the newest KEEP_BACKUPS folders of the current game
    DIR *d = opendir(GAME->backups); if (!d) return;
    char *names[512]; int n = 0; struct dirent *de;
    while ((de = readdir(d)) && n < 512) if (isBackupName(de->d_name)) names[n++] = strdup(de->d_name);
    closedir(d);
    qsort(names, n, sizeof *names, cmpStr);
    for (int i = 0; i < n; i++) {
        if (i < n - KEEP_BACKUPS) { char p[700]; snprintf(p, sizeof p, "%s/%s", GAME->backups, names[i]); removeTree(p); }
        free(names[i]);
    }
}
static bool backupArchive(const u8 *ar, size_t len, const char *tag, char *outDir, size_t outLen) {
    Entry *e; int n = archiveParse(ar, len, &e); if (n < 0) return false;
    char ts[40]; localStamp(ts, sizeof ts);
    snprintf(outDir, outLen, "%s/%s %s %s", GAME->backups, ts, g_users[g_user].safe, tag);
    bool ok = true;
    for (int i = 0; i < n; i++) {
        char p[900]; snprintf(p, sizeof p, "%s/%s", outDir, e[i].name);
        if (!writeFile(p, e[i].data, e[i].size)) ok = false;
        else { Buf chk = {0}; if (!readFile(p, &chk) || chk.len != e[i].size || memcmp(chk.p, e[i].data, chk.len)) ok = false; bufFree(&chk); }
    }
    free(e);
    pruneBackups();
    return ok;
}

// Where a key's value starts. Looks at the player's own data first (depth 2, i.e. {"playerData":{ here }}), because
// the same names also appear in nested records (e.g. a second "ShellShards" with another number).
static const char *jsonFind(const char *s, const char *key) {
    int depth = 0; bool str = false; size_t kl = strlen(key);
    for (const char *p = s; *p; p++) {
        if (str) { if (*p == '\\' && p[1]) p++; else if (*p == '"') str = false; continue; }
        if (*p == '"') { if (depth == 2 && !strncmp(p, key, kl)) return p + kl; str = true; }
        else if (*p == '{' || *p == '[') depth++; else if (*p == '}' || *p == ']') depth--;
    }
    const char *q = strstr(s, key); return q ? q + kl : NULL;
}
static double jsonNum(const char *s, const char *key) { const char *q = jsonFind(s, key); return q ? atof(q) : 0; }
static void jsonStr(const char *s, const char *key, char *out, size_t n) {
    out[0] = 0; const char *q = jsonFind(s, key); if (!q) return;
    size_t i = 0; while (*q && *q != '"' && i < n - 1) out[i++] = *q++;
    out[i] = 0;
}
static void slotFromJson(const u8 *d, size_t n, Slot *out) {
    char *s = malloc(n + 1); memcpy(s, d, n); s[n] = 0;
    out->have = true; out->pct = jsonNum(s, "\"completionPercentage\":");
    const char *pid = jsonFind(s, "\"profileID\":");
    size_t pi = pid ? (size_t)(pid - s) : n, pe = pi;
    while (pe < n && s[pe] >= '0' && s[pe] <= '9') pe++;
    out->hash = fnv64(d, n, pi, pe);
    // rosaries = the currency (geo in Hollow Knight); shards = the game's third stat (shell shards / essence)
    out->masks = (int)jsonNum(s, "\"maxHealth\":"); out->rosaries = (int)jsonNum(s, "\"geo\":"); out->shards = (int)jsonNum(s, GAME->stat3Key);
    out->hours = jsonNum(s, "\"playTime\":") / 3600.0; jsonStr(s, "\"version\":\"", out->ver, sizeof out->ver);
    char scene[64], code[40] = "";
    if (GAME->areaFromMapZone) snprintf(scene, sizeof scene, "%d", (int)jsonNum(s, "\"mapZone\":"));
    else { jsonStr(s, "\"respawnScene\":\"", scene, sizeof scene); jsonStr(s, "\"currentArea\":\"", code, sizeof code); }
    areaName(scene, code, out->area, sizeof out->area);
    free(s);
}
// A save records which slot it belongs to ("profileID"); a copy into another slot gets that slot's number
// (the PC app does the same). Every other byte stays as it was. Returns a new buffer to free.
static u8 *withProfileId(const u8 *d, size_t n, int slot, size_t *outLen) {
    char *s = malloc(n + 2); if (!s) abort();
    memcpy(s, d, n); s[n] = 0; *outLen = n;
    const char *q = jsonFind(s, "\"profileID\":");
    size_t i = q ? (size_t)(q - s) : n, e = i;
    while (e < n && s[e] >= '0' && s[e] <= '9') e++;
    if (e == i) return (u8 *)s;
    u8 *o = malloc(n + 2); if (!o) abort();
    memcpy(o, s, i); o[i] = (u8)('0' + slot); memcpy(o + i + 1, s + e, n - e);
    *outLen = i + 1 + (n - e); free(s); return o;
}
static int slotOfName(const char *name) {  // "userN.dat" -> N (1..4), else 0
    int slot = 0; char want[16];
    if (sscanf(name, "user%d.dat", &slot) != 1 || slot < 1 || slot > 4) return 0;
    snprintf(want, sizeof want, "user%d.dat", slot); return strcmp(name, want) ? 0 : slot;
}
static void readSwitchSummary(void) {
    memset(g_sw, 0, sizeof g_sw); g_swRead = false;
    Buf ar = {0};
    if (R_SUCCEEDED(mountSave()) && packSave(&ar)) {
        g_swRead = true;
        Entry *e; int n = archiveParse(ar.p, ar.len, &e);
        for (int i = 0; i < n; i++) { int slot = slotOfName(e[i].name); if (slot) slotFromJson(e[i].data, e[i].size, &g_sw[slot]); }
        if (n >= 0) free(e);
    }
    unmountSave(); bufFree(&ar);
}

static bool gameRunning(void) {   // is the current game open on this console?
    u64 pid = 0, tid = 0;
    if (R_FAILED(pmdmntGetApplicationProcessId(&pid))) return false;
    if (R_FAILED(pminfoGetProgramId(&tid, pid))) return true;
    return tid == GAME->tid;
}

// ================================================================ network
static void netInfo(void) {
    u32 gw, d1, d2;
    if (R_FAILED(nifmGetCurrentIpConfigInfo(&g_myIp, &g_mask, &gw, &d1, &d2))) g_myIp = g_mask = 0;
}
static bool sendAll(int s, const u8 *p, size_t n) {
    while (n) { ssize_t w = send(s, p, n > 65536 ? 65536 : n, 0); if (w <= 0) return false; p += w; n -= w; }
    return true;
}
static bool recvAll(int s, u8 *p, size_t n) {
    while (n) { ssize_t r = recv(s, p, n, 0); if (r <= 0) return false; p += r; n -= r; }
    return true;
}
// Connect with a timeout (ms); returns a blocking socket or -1.
static int connectTo(struct in_addr a, int ms) {
    int s = socket(AF_INET, SOCK_STREAM, 0); if (s < 0) return -1;
    int fl = fcntl(s, F_GETFL, 0); fcntl(s, F_SETFL, fl | O_NONBLOCK);
    struct sockaddr_in sa = {0}; sa.sin_family = AF_INET; sa.sin_port = htons(PORT); sa.sin_addr = a;
    if (connect(s, (struct sockaddr *)&sa, sizeof sa) != 0 && errno != EINPROGRESS) { close(s); return -1; }
    struct pollfd pf = { s, POLLOUT, 0 };
    int err = 0; socklen_t el = sizeof err;
    if (poll(&pf, 1, ms) != 1 || getsockopt(s, SOL_SOCKET, SO_ERROR, &err, &el) != 0 || err != 0) { close(s); return -1; }
    fcntl(s, F_SETFL, fl);
    struct timeval tv = { 150, 0 };
    setsockopt(s, SOL_SOCKET, SO_RCVTIMEO, &tv, sizeof tv); setsockopt(s, SOL_SOCKET, SO_SNDTIMEO, &tv, sizeof tv);
    return s;
}
// src / dst: the slot to copy from and into, for the commands that move a save (0 otherwise).
static bool requestTo(struct in_addr a, int connectMs, u32 cmd, int src, int dst, const u8 *payload, size_t len, u32 *status, Buf *out) {
    int s = connectTo(a, connectMs); if (s < 0) return false;
    u8 head[3] = { GAME->id, (u8)src, (u8)dst }; u32 hl = (cmd == CMD_HELLO || cmd == CMD_LIST_BACKUPS) ? 1 : 3;
    u32 hdr[3] = { MAGIC, cmd, (u32)(hl + len) };
    bool ok = sendAll(s, (u8 *)hdr, 12) && sendAll(s, head, hl) && (len == 0 || sendAll(s, payload, len));
    u32 rh[3];
    if (ok) ok = recvAll(s, (u8 *)rh, 12) && rh[0] == MAGIC && rh[2] < 64 * 1024 * 1024;
    if (ok) { out->len = 0; bufReserve(out, rh[2] + 1); ok = recvAll(s, out->p, rh[2]); out->len = rh[2]; out->p[out->len] = 0; *status = rh[1]; }
    close(s); return ok;
}
static bool request(u32 cmd, int src, int dst, const u8 *payload, size_t len, u32 *status, Buf *out) {
    return requestTo(g_pc, 3000, cmd, src, dst, payload, len, status, out);
}

static bool parseMac(const char *t, u8 mac[6]) {   // "001A2B3C4D5E"
    if (strlen(t) < 12) return false;
    for (int i = 0; i < 6; i++) { unsigned v; if (sscanf(t + i * 2, "%2x", &v) != 1) return false; mac[i] = (u8)v; }
    return true;
}
// HELLO reply: lines "name=", "slot=n|pct|hours|version|when|area|hash|masks|rosaries|shards", "warn=", "mac=".
static void parseHello(const char *t) {
    memset(g_pcSlots, 0, sizeof g_pcSlots); g_pcWarn[0] = 0; char name[96] = ""; g_haveMac = false;
    char *copy = strdup(t), *sp = NULL;
    for (char *ln = strtok_r(copy, "\n", &sp); ln; ln = strtok_r(NULL, "\n", &sp)) {
        if (!strncmp(ln, "name=", 5)) snprintf(name, sizeof name, "%s", ln + 5);
        else if (!strncmp(ln, "mac=", 4)) g_haveMac = parseMac(ln + 4, g_pcMac);
        else if (!strncmp(ln, "warn=", 5)) snprintf(g_pcWarn, sizeof g_pcWarn, "%s", ln + 5);
        else if (!strncmp(ln, "slot=", 5)) {
            int n = atoi(ln + 5); if (n < 1 || n > 4) continue;
            Slot *s = &g_pcSlots[n]; s->have = true;
            char *f[10] = {0}; int k = 0; char *q = ln + 5, *x;
            while (k < 10 && (x = strsep(&q, "|"))) f[k++] = x;
            if (k >= 5) { s->pct = atof(f[1]); s->hours = atof(f[2]); snprintf(s->ver, sizeof s->ver, "%s", f[3]); snprintf(s->when, sizeof s->when, "%s", f[4]); }
            if (k >= 6) snprintf(s->area, sizeof s->area, "%s", f[5]);
            s->hash = k >= 7 ? strtoull(f[6], NULL, 16) : 0;
            if (k >= 10) { s->masks = atoi(f[7]); s->rosaries = atoi(f[8]); s->shards = atoi(f[9]); }
        }
    }
    free(copy);
    snprintf(g_pcName, sizeof g_pcName, "%.60s  \xC2\xB7  %s", name[0] ? name : "PC", inet_ntoa(g_pc));
}
static bool helloAt(struct in_addr a, int ms) {
    Buf r = {0}; u32 st = 1;
    bool ok = requestTo(a, ms, CMD_HELLO, 0, 0, NULL, 0, &st, &r) && st == 0;
    if (ok) { g_pc = a; g_havePc = true; parseHello((char *)r.p); }
    bufFree(&r); return ok;
}
// The file is the PC's address on the first line and, once a PC app that sends it has answered, its hardware
// address on the second ("192.168.1.10\n001A2B3C4D5E\n").
static void rememberPc(void) {
    char t[48]; int n = snprintf(t, sizeof t, "%s\n", inet_ntoa(g_pc));
    if (g_haveMac) snprintf(t + n, sizeof t - n, "%02X%02X%02X%02X%02X%02X\n", g_pcMac[0], g_pcMac[1], g_pcMac[2], g_pcMac[3], g_pcMac[4], g_pcMac[5]);
    writeFile(CONFIG_PATH, (const u8 *)t, strlen(t));
}
static bool savedPc(struct in_addr *a, u8 *mac, bool *haveMac) {   // mac / haveMac may be NULL
    Buf b = {0}; bool ok = false;
    if (haveMac) *haveMac = false;
    if (readFile(CONFIG_PATH, &b) && b.len > 6 && b.len < 48) {
        char t[48] = {0}; memcpy(t, b.p, b.len);
        char *second = strchr(t, '\n');
        for (char *c = t; *c; c++) if (*c == '\n' || *c == '\r' || *c == ' ') *c = 0;
        ok = inet_aton(t, a) != 0;
        if (ok && second && mac && haveMac) *haveMac = parseMac(second + 1, mac);
    }
    bufFree(&b); return ok;
}

// Ask the whole network "is CherrySync there?" and connect to the PC that answers within ms.
static bool askBroadcast(int tries, int ms) {
    int s = socket(AF_INET, SOCK_DGRAM, 0); if (s < 0) return false;
    int yes = 1; setsockopt(s, SOL_SOCKET, SO_BROADCAST, &yes, sizeof yes);
    struct timeval tv = { ms / 1000, (ms % 1000) * 1000 }; setsockopt(s, SOL_SOCKET, SO_RCVTIMEO, &tv, sizeof tv);
    u32 targets[2] = { htonl(INADDR_BROADCAST), g_mask ? (g_myIp | ~g_mask) : htonl(INADDR_BROADCAST) };
    for (int i = 0; i < tries && !g_havePc; i++) {
        for (int t = 0; t < 2; t++) {
            struct sockaddr_in to = {0}; to.sin_family = AF_INET; to.sin_port = htons(PORT); to.sin_addr.s_addr = targets[t];
            sendto(s, "SKSY?", 5, 0, (struct sockaddr *)&to, sizeof to);
        }
        char buf[160]; struct sockaddr_in from; socklen_t fl = sizeof from;
        int n = recvfrom(s, buf, sizeof buf - 1, 0, (struct sockaddr *)&from, &fl);
        if (n >= 5 && !memcmp(buf, "SKSY!", 5)) helloAt(from.sin_addr, 3000);
    }
    close(s); return g_havePc;
}

// Wake-on-LAN. The signal (a "magic packet") is six FF bytes, then the PC's hardware address sixteen times, sent to
// everything on the network; a sleeping PC's network card that sees its own address wakes the PC. A PC that is
// awake ignores it, so it is safe to send without knowing.
static void sendWake(const u8 mac[6]) {
    int s = socket(AF_INET, SOCK_DGRAM, 0); if (s < 0) return;
    int yes = 1; setsockopt(s, SOL_SOCKET, SO_BROADCAST, &yes, sizeof yes);
    u8 pkt[102]; memset(pkt, 0xFF, 6);
    for (int i = 0; i < 16; i++) memcpy(pkt + 6 + i * 6, mac, 6);
    u32 targets[2] = { htonl(INADDR_BROADCAST), g_mask ? (g_myIp | ~g_mask) : htonl(INADDR_BROADCAST) };
    for (int t = 0; t < 2; t++) {
        struct sockaddr_in to = {0}; to.sin_family = AF_INET; to.sin_port = htons(WOL_PORT); to.sin_addr.s_addr = targets[t];
        sendto(s, pkt, sizeof pkt, 0, (struct sockaddr *)&to, sizeof to);
    }
    close(s);
}
static void wakeOverlay(int secsLeft) {
    char body[160]; snprintf(body, sizeof body, "No answer, so the PC may be asleep. Waking it up... %d s\nPress B to stop waiting.", secsLeft);
    overlay("WAKING THE PC", body, false);
}
static bool pressedB(void) { padUpdate(&pad); return ((padGetButtonsDown(&pad) | padGetButtons(&pad)) & HidNpadButton_B) != 0; }
// Keep the signal going and wait for CherrySync on the PC to answer, at its last address or anywhere on the network.
// Returns false when it never answered; *stopped says the player pressed B.
static bool waitForWake(struct in_addr a, const u8 mac[6], bool *stopped) {
    time_t start = time(NULL), end = start + WAKE_WAIT_S; *stopped = false;
    for (time_t now = start; now < end && appletMainLoop(); now = time(NULL)) {
        wakeOverlay((int)(end - now));
        if (now - start < 6) sendWake(mac);
        if (pressedB()) { *stopped = true; return false; }
        if (askBroadcast(1, 400) || helloAt(a, 400)) return true;
        if (pressedB()) { *stopped = true; return false; }
        svcSleepThread(200000000);
    }
    return false;
}

// Find the PC: 1) broadcast, 2) the last PC used, 3) wake that PC up and wait for it, 4) every address on this subnet.
static bool findPc(void) {
    netInfo(); g_havePc = false; memset(g_pcSlots, 0, sizeof g_pcSlots); g_pcWarn[0] = 0;
    if (!g_myIp) return false;
    struct in_addr a; u8 mac[6]; bool haveMac = false, stopped = false, saved = savedPc(&a, mac, &haveMac);
    if (haveMac) sendWake(mac);   // straight away, in case the PC is asleep: it then has a head start on the search below
    askBroadcast(3, 600);
    if (!g_havePc && saved) helloAt(a, 2000);
    if (!g_havePc && haveMac && waitForWake(a, mac, &stopped)) setStatus(false, "Woke up the PC.");
    if (!g_havePc && !stopped && g_mask) {
        u32 net = ntohl(g_myIp & g_mask), hosts = ~ntohl(g_mask);
        if (hosts > 1 && hosts <= 255) {
            overlay("SEARCHING", "No answer to the broadcast. Trying each address on your network...", false);
            for (u32 base = 1; base < hosts && !g_havePc; base += 16) {
                int fds[16]; u32 ips[16]; int cnt = 0;
                for (u32 h = base; h < base + 16 && h < hosts; h++) {
                    u32 ip = htonl(net | h); if (ip == g_myIp) continue;
                    int fd = socket(AF_INET, SOCK_STREAM, 0); if (fd < 0) continue;
                    fcntl(fd, F_SETFL, fcntl(fd, F_GETFL, 0) | O_NONBLOCK);
                    struct sockaddr_in sa = {0}; sa.sin_family = AF_INET; sa.sin_port = htons(PORT); sa.sin_addr.s_addr = ip;
                    connect(fd, (struct sockaddr *)&sa, sizeof sa);
                    fds[cnt] = fd; ips[cnt] = ip; cnt++;
                }
                struct pollfd pf[16];
                for (int i = 0; i < cnt; i++) { pf[i].fd = fds[i]; pf[i].events = POLLOUT; pf[i].revents = 0; }
                if (cnt) poll(pf, cnt, 400);
                u32 hit = 0;
                for (int i = 0; i < cnt; i++) {
                    int err = 0; socklen_t el = sizeof err;
                    if (!hit && (pf[i].revents & POLLOUT) && getsockopt(fds[i], SOL_SOCKET, SO_ERROR, &err, &el) == 0 && err == 0) hit = ips[i];
                    close(fds[i]);
                }
                if (hit) helloAt((struct in_addr){ hit }, 2000);
            }
        }
    }
    if (g_havePc) rememberPc();
    return g_havePc;
}
static bool refreshPc(void) {  // re-ask the known PC, else search again
    if (g_havePc && helloAt(g_pc, 2000)) return true;
    return findPc();
}

static void askPcIp(void) {
    SwkbdConfig kbd; char out[32] = {0};
    if (R_FAILED(swkbdCreate(&kbd, 0))) return;
    swkbdConfigMakePresetDefault(&kbd);
    swkbdConfigSetType(&kbd, SwkbdType_NumPad);
    swkbdConfigSetLeftOptionalSymbolKey(&kbd, ".");
    swkbdConfigSetStringLenMax(&kbd, 15);
    swkbdConfigSetHeaderText(&kbd, "PC address (shown in the CherrySync window on the PC)");
    struct in_addr a;
    if (savedPc(&a, NULL, NULL)) swkbdConfigSetInitialText(&kbd, inet_ntoa(a));
    Result rc = swkbdShow(&kbd, out, sizeof out);
    swkbdClose(&kbd);
    if (R_FAILED(rc) || !out[0]) return;
    if (!inet_aton(out, &a)) { setStatus(true, "'%s' is not an IP address.", out); return; }
    overlay("CONNECTING", "Asking the PC at that address...", false);
    netInfo();
    if (helloAt(a, 4000)) { rememberPc(); setStatus(false, "Connected to the PC."); }
    else setStatus(true, "No answer from %s. Check that CherrySync is open on the PC and both are on the same network.", out);
}

// ================================================================ actions
// A sync copies ONE slot into a slot the player picks; nothing else on the receiving side is touched.
static void slotLine(const Slot *s, char *o, size_t n) {   // "30%, 14h 55m 03s, City of Tears"
    char pt[32]; fmtPlay(s->hours, pt, sizeof pt);
    snprintf(o, n, "%.0f%%, %s%s%s", s->pct, pt, s->area[0] ? ", " : "", s->area);
}
// A list over the main screen: up / down to move, A to choose, B to cancel. Returns the row chosen, or -1.
// tags[i] (may be NULL) is shown at the right of row i, in red when warn[i].
static int pickList(const char *title, const char *intro, char lines[][160], const char *const *tags, const bool *warn, int n, int sel) {
    while (appletMainLoop()) {
        drawScreen();
        fillRect(0, 0, SCR_W, SCR_H, C_SCRIM);
        const int w = 940, rowH = 54, h = 132 + n * rowH + 76, x = (SCR_W - w) / 2, y = (SCR_H - h) / 2 - 10;
        fillRound(x, y, w, h, 22, C_DIALOG);
        strokeRound(x, y, w, h, 22, C_ACC(200));
        drawText(F_HEAD, x + 36, y + 30, C_TEXT, title);
        fillRect(x + 36, y + 74, w - 72, 1, C_ACC(160));
        drawText(F_SMALL, x + 36, y + 86, C_DIM, intro);
        for (int i = 0; i < n; i++) {
            int ry = y + 128 + i * rowH;
            fillRound(x + 24, ry, w - 48, rowH - 8, 12, i == sel ? C_ROW_SEL : C_PANEL(190));
            if (i == sel) strokeRound(x + 24, ry, w - 48, rowH - 8, 12, C_ACC(230));
            drawText(F_BODY, x + 44, ry + 6, C_TEXT, lines[i]);
            if (tags && tags[i]) drawText(F_SMALL, x + w - 44 - textWidth(F_SMALL, tags[i]), ry + 10, warn && warn[i] ? C_WARN : C_GOOD, tags[i]);
        }
        int bw = buttonWidth("A", "Choose") + 48 + buttonWidth("B", "Cancel"), bx = x + (w - bw) / 2, by = y + h - 54;
        drawButton(bx, by, "A", "Choose", NULL); drawButton(bx + buttonWidth("A", "Choose") + 48, by, "B", "Cancel", NULL);
        gfxPresent();
        u64 k = waitButtons(HidNpadButton_AnyUp | HidNpadButton_AnyDown | HidNpadButton_A | HidNpadButton_B | HidNpadButton_Plus);
        if (k & (HidNpadButton_B | HidNpadButton_Plus)) return -1;
        if (k & HidNpadButton_A) return sel;
        if ((k & HidNpadButton_AnyUp) && sel > 0) sel--;
        if ((k & HidNpadButton_AnyDown) && sel < n - 1) sel++;
    }
    return -1;
}
// Which slot to copy from. With only one save there is nothing to ask. Returns the slot, or 0 if cancelled.
static int pickSource(const Slot *slots, const char *sName) {
    int map[4], n = 0; char lines[4][160];
    for (int s = 1; s <= 4; s++) {
        if (!slots[s].have) continue;
        char d[112]; slotLine(&slots[s], d, sizeof d);
        snprintf(lines[n], sizeof lines[n], "Slot %d:  %s", s, d); map[n++] = s;
    }
    if (n == 0) return 0;
    if (n == 1) return map[0];
    char title[64]; snprintf(title, sizeof title, "WHICH %s SAVE?", sName);
    int i = pickList(title, "Pick the save to copy.", lines, NULL, NULL, n, 0);
    return i < 0 ? 0 : map[i];
}
// Which slot to copy it into. All four slots are offered and the first empty one is preselected, so replacing
// a save is always a deliberate pick. Returns the slot, or 0 if cancelled.
static int pickDest(const Slot *src, const Slot *slots, const char *dName) {
    char lines[4][160]; const char *tags[4]; bool warn[4]; int sel = -1;
    for (int s = 1; s <= 4; s++) {
        if (slots[s].have) {
            char d[112]; slotLine(&slots[s], d, sizeof d);
            snprintf(lines[s - 1], sizeof lines[0], "Slot %d:  %s", s, d);
            bool same = sameSave(src, &slots[s]);
            tags[s - 1] = same ? "SAME SAVE" : secsOf(slots[s].hours) > secsOf(src->hours) ? "REPLACE  \xC2\xB7  HAS MORE PLAY TIME" : "REPLACE"; warn[s - 1] = !same;
        } else {
            snprintf(lines[s - 1], sizeof lines[0], "Slot %d:  empty", s); tags[s - 1] = "EMPTY"; warn[s - 1] = false;
            if (sel < 0) sel = s - 1;
        }
    }
    char title[64], intro[160]; snprintf(title, sizeof title, "INTO WHICH %s SLOT?", dName);
    char d[112]; slotLine(src, d, sizeof d); snprintf(intro, sizeof intro, "Copying:  %s", d);
    int i = pickList(title, intro, lines, tags, warn, 4, sel < 0 ? 0 : sel);
    return i < 0 ? 0 : i + 1;
}
// The last question before a copy. sWhat: "The Switch's slot 1" / "This backup". Returns the dialog title.
static const char *confirmText(char *o, size_t n, const Slot *src, const char *sWhat, const Slot *dst, int dstSlot, const char *dName) {
    char a[112], b[112]; slotLine(src, a, sizeof a);
    if (!dst->have) {
        snprintf(o, n, "%s (%s) is copied into %s slot %d, which is empty.\nNothing is replaced, and the other slots are not touched.", sWhat, a, dName, dstSlot);
        return "COPY INTO AN EMPTY SLOT?";
    }
    slotLine(dst, b, sizeof b);
    if (sameSave(src, dst)) { snprintf(o, n, "%s slot %d already holds this same save (%s).\nCopying it again changes nothing.", dName, dstSlot, b); return "COPY IT AGAIN?"; }
    snprintf(o, n, "%s (%s)\nREPLACES %s slot %d (%s).\n%sThe %s save is backed up first. The other slots are not touched.", sWhat, a, dName, dstSlot, b,
             secsOf(dst->hours) > secsOf(src->hours) ? "Careful: the save being replaced has MORE play time.\n" : "", dName);
    return "REPLACE THIS SLOT?";
}

static void doPush(int src, int dst) {   // the Switch's slot src -> PC slot dst
    if (gameRunning()) { setStatus(true, "Close %s on the Switch first (Home, then X), so the save is complete.", GAME->name); return; }
    overlay("SENDING", "Reading the Switch save...", false);
    Buf ar = {0};
    bool ok = R_SUCCEEDED(mountSave()) && packSave(&ar);
    unmountSave();
    if (!ok) { setStatus(true, "Could not read the Switch save."); bufFree(&ar); return; }
    char dir[600];
    backupArchive(ar.p, ar.len, "sent to PC", dir, sizeof dir);   // a copy of exactly what was sent
    overlay("SENDING", "Sending to the PC and applying it there. This can take about 20 seconds while Steam updates achievements...", false);
    Buf r = {0}; u32 st = 1;
    if (!request(CMD_PUSH, src, dst, ar.p, ar.len, &st, &r)) setStatus(true, "Lost the connection to the PC. Check the CherrySync window on the PC.");
    else setStatus(st != 0, "%s%s", st == 0 ? "" : "The PC refused: ", (char *)r.p);
    bufFree(&ar); bufFree(&r);
}

static int writeEntries(Entry *e, int n, char *msg, size_t msgLen, int *failed) {
    int written = 0; *failed = 0;
    for (int i = 0; i < n; i++) {
        char path[300];
        if (!strcmp(e[i].name, "__message__")) { snprintf(msg, msgLen, "%.*s", (int)(e[i].size < msgLen - 1 ? e[i].size : msgLen - 1), (const char *)e[i].data); continue; }
        if (!strcmp(e[i].name, "__delete__")) {
            char *list = strndup((const char *)e[i].data, e[i].size), *sp = NULL;
            for (char *ln = strtok_r(list, "\n", &sp); ln; ln = strtok_r(NULL, "\n", &sp)) {
                if (strstr(ln, "..") || ln[0] == '/') continue;
                snprintf(path, sizeof path, "save:/%s", ln); remove(path); fsdevCommitDevice("save");
            }
            free(list); continue;
        }
        snprintf(path, sizeof path, "save:/%s", e[i].name);
        bool ok = writeFile(path, e[i].data, e[i].size) && R_SUCCEEDED(fsdevCommitDevice("save"));
        if (ok) { Buf chk = {0}; ok = readFile(path, &chk) && chk.len == e[i].size && !memcmp(chk.p, e[i].data, chk.len); bufFree(&chk); }
        if (ok) written++; else (*failed)++;
    }
    return written;
}

static void putEntry(Buf *ar, const char *name, const void *d, size_t n) {
    u16 nl = (u16)strlen(name); bufU16(ar, nl); bufPut(ar, name, nl); bufU32(ar, (u32)n); bufPut(ar, d, n);
}
// Builds what to apply from a backup folder on the SD card: its slot `from` and that slot's restore points go
// into slot `to`, whose own restore points are removed (shared.dat is left alone, so no achievements are lost).
static bool buildFromSdBackup(const Buf *snap, const Buf *cur, const char *when, int from, int to, Buf *out) {
    Entry *se, *ce; int sn = archiveParse(snap->p, snap->len, &se); if (sn < 0) return false;
    int cn = archiveParse(cur->p, cur->len, &ce); if (cn < 0) { free(se); return false; }
    char userFrom[24], userTo[24], rpFrom[32], rpTo[32]; bool found = false; u32 count = 0;
    snprintf(userFrom, sizeof userFrom, "user%d.dat", from); snprintf(userTo, sizeof userTo, "user%d.dat", to);
    snprintf(rpFrom, sizeof rpFrom, "Restore_Points%d/", from); snprintf(rpTo, sizeof rpTo, "Restore_Points%d/", to);
    size_t rl = strlen(rpFrom);
    out->len = 0; bufU32(out, 0);
    for (int i = 0; i < sn; i++) {
        if (!strcmp(se[i].name, userFrom)) {
            if (from == to) putEntry(out, userTo, se[i].data, se[i].size);
            else { size_t nl; u8 *d = withProfileId(se[i].data, se[i].size, to, &nl); putEntry(out, userTo, d, nl); free(d); }
            found = true; count++;
        } else if (!strncmp(se[i].name, rpFrom, rl)) {
            char nm[300]; snprintf(nm, sizeof nm, "%s%s", rpTo, se[i].name + rl);
            putEntry(out, nm, se[i].data, se[i].size); count++;
        }
    }
    Buf del = {0};
    for (int i = 0; i < cn; i++) {
        if (strncmp(ce[i].name, rpTo, rl)) continue;
        bool keep = false;
        for (int j = 0; j < sn && !keep; j++) keep = !strncmp(se[j].name, rpFrom, rl) && !strcmp(se[j].name + rl, ce[i].name + rl);
        if (!keep) { if (del.len) bufPut(&del, "\n", 1); bufPut(&del, ce[i].name, strlen(ce[i].name)); }
    }
    if (del.len) { putEntry(out, "__delete__", del.p, del.len); count++; }
    char msg[200]; int ml = snprintf(msg, sizeof msg, "Put the Switch backup from %s into slot %d.", when, to);
    putEntry(out, "__message__", msg, ml); count++;
    memcpy(out->p, &count, 4);
    bufFree(&del); free(se); free(ce);
    return found;
}

typedef enum { SRC_PC, SRC_PC_BACKUP, SRC_SD_BACKUP } Source;
// Copies slot `from` of the PC's save, of a PC backup (id) or of an SD backup folder (path) into this Switch's slot `to`.
static void receive(Source src, const char *ref, const char *when, int from, int to) {
    if (gameRunning()) { setStatus(true, "Close %s on the Switch first (Home, then X), then try again.", GAME->name); return; }
    overlay("RECEIVING", "Backing up the Switch save to the SD card...", false);
    Buf ar = {0}, r = {0}, snap = {0};
    Entry *e = NULL; int n = -1;
    char dir[600] = "";
    if (src == SRC_SD_BACKUP && !packFolder(ref, &snap)) { setStatus(true, "Could not read that backup. Nothing was changed."); goto done; }  // read it before pruning can remove it
    if (R_FAILED(mountSave()) || !packSave(&ar)) { setStatus(true, "Could not read the Switch save. Nothing was changed."); goto done; }
    if (!backupArchive(ar.p, ar.len, src == SRC_PC ? "before PC import" : "before restoring a backup", dir, sizeof dir)) {
        setStatus(true, "Could not back up the Switch save to the SD card. Nothing was changed."); goto done;
    }
    if (src == SRC_SD_BACKUP) {
        if (!buildFromSdBackup(&snap, &ar, when, from, to, &r)) { setStatus(true, "That backup has no save in slot %d. Nothing was changed.", from); goto done; }
    } else {
        overlay("RECEIVING", src == SRC_PC ? "Asking the PC for its save..." : "Asking the PC for that backup...", false);
        u32 st = 1; bool ok;
        if (src == SRC_PC) ok = request(CMD_PULL, from, to, ar.p, ar.len, &st, &r);
        else {
            Buf pl = {0}; u16 il = strlen(ref); bufU16(&pl, il); bufPut(&pl, ref, il); bufPut(&pl, ar.p, ar.len);
            ok = request(CMD_PULL_BACKUP, from, to, pl.p, pl.len, &st, &r); bufFree(&pl);
        }
        if (!ok) { setStatus(true, "Lost the connection to the PC. Nothing was changed."); goto done; }
        if (st != 0) { setStatus(true, "The PC refused: %s", (char *)r.p); goto done; }
    }
    n = archiveParse(r.p, r.len, &e);
    if (n <= 0) { setStatus(true, "Got something unreadable. Nothing was changed."); goto done; }
    overlay("RECEIVING", "Writing the save and checking every file...", false);
    char msg[700] = ""; int failed;
    int written = writeEntries(e, n, msg, sizeof msg, &failed);
    if (failed) {  // put the original files back
        Entry *orig; int on = archiveParse(ar.p, ar.len, &orig), f2 = 0; char dummy[8];
        if (on >= 0) { if (on > 0) writeEntries(orig, on, dummy, sizeof dummy, &f2); free(orig); }
        setStatus(true, "%d file(s) could not be written, so the original save was put back%s. Backup: %s",
                  failed, f2 ? " (only partly!)" : "", dir + 5);
    } else setStatus(false, "Done: %d files written and checked.\n%s", written, msg);
done:
    if (n >= 0) free(e);
    unmountSave(); bufFree(&ar); bufFree(&r); bufFree(&snap);
    readSwitchSummary();
}

// ================================================================ backups screen
// One row per saved slot (a backup holding two slots shows as two rows). slot = the row's slot in slots[].
typedef struct { bool onPc, pcSave; int slot; char id[256], when[24], label[128], who[40]; Slot slots[5]; } Snap;   // label = what this copy is; who = profile (several users only)
static Snap *g_snaps = NULL; static int g_snapCount = 0, g_snapCap = 0;
static int cmpSnap(const void *a, const void *b) {   // newest first, then by slot
    const Snap *x = a, *y = b; int c = strcmp(y->when, x->when);
    return c ? c : x->onPc != y->onPc ? (int)x->onPc - (int)y->onPc : x->slot - y->slot;
}
static Snap *addSnap(void) {
    if (g_snapCount == g_snapCap) { g_snapCap = g_snapCap ? g_snapCap * 2 : 32; g_snaps = realloc(g_snaps, g_snapCap * sizeof(Snap)); }
    Snap *s = &g_snaps[g_snapCount++]; memset(s, 0, sizeof *s); return s;
}
static int sdBackupFolders(char names[][256], int max) {   // the current game's backup folders
    DIR *d = opendir(GAME->backups); if (!d) return 0;
    int n = 0; struct dirent *de;
    while ((de = readdir(d)) && n < max) if (isBackupName(de->d_name)) snprintf(names[n++], 256, "%s", de->d_name);
    closedir(d); return n;
}
static bool g_pcListOk = false;
static void loadSnaps(void) {
    g_snapCount = 0;
    static char names[256][256]; int n = sdBackupFolders(names, 256);
    for (int i = 0; i < n; i++) {   // "YYYY-MM-DD_HH-MM-SS <nick> <what>"
        const char *nm = names[i];
        Snap *s = addSnap(); s->onPc = false; s->pcSave = false;
        snprintf(s->id, sizeof s->id, "%s/%s", GAME->backups, nm);
        snprintf(s->when, sizeof s->when, "%.10s %.2s:%.2s", nm, nm + 11, nm + 14);
        const char *tag = nm + 20, *what = tag;   // "<nick> <what>"
        static const char *const kinds[][2] = { { "before PC import", "Taken just before the PC's save replaced it" },
                                                { "sent to PC", "The save that was sent to the PC" },
                                                { "before restoring a backup", "Taken just before a backup was restored" } };
        for (int k = 0; k < 3; k++) {
            size_t tl = strlen(tag), kl = strlen(kinds[k][0]);
            if (tl >= kl && !strcmp(tag + tl - kl, kinds[k][0])) { what = kinds[k][1]; break; }
        }
        snprintf(s->label, sizeof s->label, "%s", what);
        if (g_userCount > 1) { int nl = (int)strcspn(tag, " "); snprintf(s->who, sizeof s->who, "%.*s", nl < 39 ? nl : 39, tag); }
        bool any = false;
        for (int k = 1; k <= 4; k++) {
            char p[600]; snprintf(p, sizeof p, "%s/user%d.dat", s->id, k);
            Buf b = {0}; if (readFile(p, &b) && b.len) { slotFromJson(b.p, b.len, &s->slots[k]); any = true; } bufFree(&b);
        }
        if (!any) g_snapCount--;
    }
    g_pcListOk = false;
    Buf r = {0}; u32 st = 1;
    if (g_havePc && request(CMD_LIST_BACKUPS, 0, 0, NULL, 0, &st, &r) && st == 0) {
        g_pcListOk = true;
        char *sp = NULL;
        for (char *ln = strtok_r((char *)r.p, "\n", &sp); ln; ln = strtok_r(NULL, "\n", &sp)) {
            char *f[5] = {0}; int k = 0; char *q = ln, *x;
            while (k < 5 && (x = strsep(&q, "\t"))) f[k++] = x;
            if (k < 5 || strcmp(f[2], "pc")) continue;   // the Switch's own copies are already on the SD card
            Snap *s = addSnap(); s->onPc = true; s->pcSave = true;
            snprintf(s->id, sizeof s->id, "%s", f[0]); snprintf(s->when, sizeof s->when, "%s", f[1]);
            snprintf(s->label, sizeof s->label, "%s", f[3]);
            char *sp2 = NULL;
            for (char *sl = strtok_r(f[4], ";", &sp2); sl; sl = strtok_r(NULL, ";", &sp2)) {
                char *g[9] = {0}; int m = 0; char *qq = sl, *y;
                while (m < 9 && (y = strsep(&qq, "|"))) g[m++] = y;
                int slot = atoi(g[0]); if (m < 4 || slot < 1 || slot > 4) continue;
                s->slots[slot].have = true; s->slots[slot].pct = atof(g[1]); s->slots[slot].hours = atof(g[2]);
                snprintf(s->slots[slot].ver, sizeof s->slots[slot].ver, "%s", g[3]);
                if (m >= 5) snprintf(s->slots[slot].area, sizeof s->slots[slot].area, "%s", g[4]);
                s->slots[slot].hash = m >= 6 ? strtoull(g[5], NULL, 16) : 0;
                if (m >= 9) { s->slots[slot].masks = atoi(g[6]); s->slots[slot].rosaries = atoi(g[7]); s->slots[slot].shards = atoi(g[8]); }
            }
        }
    }
    bufFree(&r);
    // one row per saved slot: the first slot stays in its entry, every further slot gets a copy of it
    int n0 = g_snapCount;
    for (int i = 0; i < n0; i++)
        for (int k = 1; k <= 4; k++) {
            if (!g_snaps[i].slots[k].have) continue;
            if (!g_snaps[i].slot) g_snaps[i].slot = k;
            else { Snap *c = addSnap(); *c = g_snaps[i]; c->slot = k; }
        }
    int keep = 0;
    for (int i = 0; i < g_snapCount; i++) if (g_snaps[i].slot) g_snaps[keep++] = g_snaps[i];
    g_snapCount = keep;
    qsort(g_snaps, g_snapCount, sizeof(Snap), cmpSnap);
}

#define ROWS 6
static void drawBackups(int sel, int top) {
    gfxBegin();
    drawLogo(48, 28);
    drawText(F_TITLE, 178, 40, C_PAGE, "BACKUPS");
    drawText(F_BODY, 182, 104, C_PAGE_DIM, g_havePc ? (g_pcListOk ? "Put any saved copy into a slot you pick, on the Switch or the PC."
                                                              : "Saved copies on this Switch. (Could not get the PC's list.)")
                                               : "Saved copies on this Switch. Connect to the PC to see its backups too.");
    fillRect(56, 160, SCR_W - 112, 1, C_PAGE_LINE); fillCircle(SCR_W / 2, 160.5f, 4, C_PAGE);
    if (g_snapCount == 0) drawText(F_BODY, 80, 200, C_PAGE_DIM, "No backups yet. One is made automatically before every sync.");
    else {
        char pos[32]; snprintf(pos, sizeof pos, "%d of %d", sel + 1, g_snapCount);
        drawText(F_SMALL, SCR_W - 56 - textWidth(F_SMALL, pos), 58, C_PAGE_DIM, pos);
    }
    for (int i = top; i < g_snapCount && i < top + ROWS; i++) {
        Snap *s = &g_snaps[i]; int y = 176 + (i - top) * 77, x = 56, w = SCR_W - 112;
        bool on = i == sel;
        fillRound(x, y, w, 70, 14, on ? C_ROW_SEL : C_PANEL(190));
        if (on) strokeRound(x, y, w, 70, 14, C_ACC(230));
        // where it came from
        const char *chip = s->pcSave ? "PC SAVE" : "SWITCH SAVE"; int cw = textWidth(F_SMALL, chip);
        fillRound(x + 20, y + 21, cw + 24, 28, 14, s->pcSave ? C_ACCENT : C_CHIP);
        drawText(F_SMALL, x + 32, y + 22, C_ON_ACC, chip);
        // when + where, and what this copy is
        int sl = s->slot;
        Slot *b = &s->slots[sl];
        char head[140]; snprintf(head, sizeof head, "%s%s%s%s%s", s->when, b->area[0] ? "  \xC2\xB7  " : "", b->area, s->who[0] ? "  \xC2\xB7  " : "", s->who);
        drawText(F_BOLD, x + 190, y + 8, C_TEXT, head);
        int statW = drawStats(x + 190, y + 40, b, true);
        // progress, and how it compares with the saves now
        char pt[32]; fmtPlay(b->hours, pt, sizeof pt);
        char sum[96]; snprintf(sum, sizeof sum, "Slot %d:  %.0f%%  \xC2\xB7  %s", sl, b->pct, pt);
        drawText(F_BODY, x + w - 24 - textWidth(F_BODY, sum), y + 6, C_TEXT, sum);
        char cmp[160]; bool gone; (void)statW;
        whereText(b, g_sw, g_havePc ? g_pcSlots : NULL, cmp, sizeof cmp, &gone);
        drawText(F_SMALL, x + w - 24 - textWidth(F_SMALL, cmp), y + 40, gone ? C_GOOD : C_DIM, cmp);
    }
    if (top > 0) drawText(F_SMALL, SCR_W / 2 - 6, 162, C_PAGE_DIM, "\xE2\x80\xA6");
    const char *l[4], *t[4]; int n = 0;
    if (g_snapCount) { l[n] = "A"; t[n++] = "Put on Switch"; l[n] = "Y"; t[n++] = "Put on PC"; }
    l[n] = "X"; t[n++] = "Delete Switch backups";
    l[n] = "B"; t[n++] = "Back";
    drawHintBar(l, t, n);
}

static void clearSdBackups(void) {
    static char names[256][256]; int n = sdBackupFolders(names, 256);
    if (n == 0) { overlay("NOTHING TO DELETE", "There are no backups on this Switch.\n\nPress A to continue.", false); waitButtons(HidNpadButton_A | HidNpadButton_B | HidNpadButton_Plus); return; }
    char body[400];
    snprintf(body, sizeof body, "This permanently deletes all %d %s backup folder(s) in sd:%s, including the copies made before each sync. "
             "There is no recycle bin on the Switch, so this can't be undone.\nThe PC's backups are not touched.", n, GAME->name, GAME->backups + 5);
    overlay("DELETE ALL SWITCH BACKUPS?", body, true);
    if (!(waitButtons(HidNpadButton_A | HidNpadButton_B | HidNpadButton_Plus) & HidNpadButton_A)) return;
    overlay("DELETING", "Deleting the Switch backups...", false);
    for (int i = 0; i < n; i++) { char p[600]; snprintf(p, sizeof p, "%s/%.255s", GAME->backups, names[i]); removeTree(p); }
    int left = sdBackupFolders(names, 256);
    snprintf(body, sizeof body, left ? "%d backup folder(s) could not be deleted." : "Deleted %d Switch backup folder(s).\n\nPress A to continue.", left ? left : n);
    overlay(left ? "SOME BACKUPS ARE LEFT" : "BACKUPS DELETED", body, false);
    waitButtons(HidNpadButton_A | HidNpadButton_B | HidNpadButton_Plus);
}

// Returns true when something was restored (the main screen then shows the result).
static bool restoreSnap(const Snap *s, bool toSwitch) {
    if (!toSwitch || s->onPc) {
        if (!g_havePc || !refreshPc()) { setStatus(true, "The PC is not answering. Open CherrySync on the PC, then try again."); return true; }
    }
    const Slot *src = &s->slots[s->slot], *to = toSwitch ? g_sw : g_pcSlots; const char *dName = toSwitch ? "Switch" : "PC";
    int dst = pickDest(src, to, dName); if (!dst) return false;
    char body[900]; const char *title = confirmText(body, sizeof body, src, "This backup", &to[dst], dst, dName);
    overlay(title, body, true);
    if (!(waitButtons(HidNpadButton_A | HidNpadButton_B | HidNpadButton_Plus) & HidNpadButton_A)) return false;
    if (toSwitch) { receive(s->onPc ? SRC_PC_BACKUP : SRC_SD_BACKUP, s->id, s->when, s->slot, dst); return true; }
    Buf r = {0}; u32 st = 1; bool ok;
    if (s->onPc) {
        overlay("RESTORING", "Asking the PC to put that backup into the slot...", false);
        ok = request(CMD_RESTORE_PC, s->slot, dst, (const u8 *)s->id, strlen(s->id), &st, &r);
    } else {
        overlay("RESTORING", "Sending the backup to the PC. Steam may take a few seconds...", false);
        Buf ar = {0};
        if (!packFolder(s->id, &ar)) { setStatus(true, "Could not read that backup."); return true; }
        ok = request(CMD_PUSH, s->slot, dst, ar.p, ar.len, &st, &r); bufFree(&ar);
    }
    if (!ok) setStatus(true, "Lost the connection to the PC. Check the CherrySync window on the PC.");
    else setStatus(st != 0, "%s%s", st == 0 ? "" : "The PC refused: ", (char *)r.p);
    bufFree(&r);
    return true;
}

static void backupsScreen(void) {
    overlay("BACKUPS", "Reading the backups...", false);
    loadSnaps();
    int sel = 0, top = 0;
    while (appletMainLoop()) {
        if (sel >= g_snapCount) sel = g_snapCount ? g_snapCount - 1 : 0;
        if (sel < top) top = sel;
        if (sel >= top + ROWS) top = sel - ROWS + 1;
        drawBackups(sel, top); gfxPresent();
        u64 k = waitButtons(HidNpadButton_AnyUp | HidNpadButton_AnyDown | HidNpadButton_A | HidNpadButton_Y | HidNpadButton_X |
                            HidNpadButton_B | HidNpadButton_Plus | HidNpadButton_L);
        if (k & (HidNpadButton_B | HidNpadButton_Plus | HidNpadButton_L)) break;
        if ((k & HidNpadButton_AnyUp) && sel > 0) sel--;
        if ((k & HidNpadButton_AnyDown) && sel < g_snapCount - 1) sel++;
        if (k & HidNpadButton_X) { clearSdBackups(); overlay("BACKUPS", "Reading the backups...", false); loadSnaps(); }
        if ((k & (HidNpadButton_A | HidNpadButton_Y)) && g_snapCount) {
            if (restoreSnap(&g_snaps[sel], k & HidNpadButton_A)) break;
        }
    }
    free(g_snaps); g_snaps = NULL; g_snapCount = g_snapCap = 0;
}

// ================================================================ main
int main(int argc, char **argv) {
    padConfigureInput(1, HidNpadStyleSet_NpadStandard);
    padInitializeDefault(&pad);
    bool gfxOk = gfxInit();
    if (gfxOk) loadAreas();
    if (!gfxOk) {
        consoleInit(NULL); printf("CherrySync: could not load its graphics (romfs). Press + to exit.\n"); consoleUpdate(NULL);
        while (appletMainLoop()) { padUpdate(&pad); if (padGetButtonsDown(&pad) & HidNpadButton_Plus) break; svcSleepThread(16000000); }
        consoleExit(NULL); return 0;
    }
    accountInitialize(AccountServiceType_System);
    pmdmntInitialize(); pminfoInitialize();
    socketInitializeDefault();
    nifmInitialize(NifmServiceType_User);
    mkdir("sdmc:/switch/CherrySync", 0777);
    {   // carried over from when this app was called SilkSync: its backups and the PC's address; then the old app is removed
        struct stat st;
        if (stat("sdmc:/switch/CherrySync/backups", &st) != 0) rename("sdmc:/switch/SilkSync/backups", "sdmc:/switch/CherrySync/backups");
        mkdir("sdmc:/config", 0777); mkdir("sdmc:/config/cherrysync", 0777);
        if (stat(CONFIG_PATH, &st) != 0) rename("sdmc:/config/silksync/pc.txt", CONFIG_PATH);
        rmdir("sdmc:/config/silksync");
        if (stat("sdmc:/switch/SilkSync/backups", &st) != 0) { remove("sdmc:/switch/SilkSync/SilkSync.nro"); rmdir("sdmc:/switch/SilkSync"); }   // only once its backups are safely moved
    }
    for (int gi = 0; gi < GAME_COUNT; gi++) mkdir(GAMES[gi].backups, 0777);   // Silksong's (the top folder) comes first
    mkdir("sdmc:/config", 0777); mkdir("sdmc:/config/cherrysync", 0777);

    // which games have a save here; start on Hollow Knight if it has one, else on the first game that does
    int first = -1;
    for (int gi = 0; gi < GAME_COUNT; gi++) { g_game = gi; findUsers(); g_gameHas[gi] = g_userCount > 0; if (g_gameHas[gi] && first < 0) first = gi; }
    g_game = g_gameHas[DEFAULT_GAME] || first < 0 ? DEFAULT_GAME : first; findUsers();
    if (g_userCount == 0) {
        netInfo();
        setStatus(true, "No Hollow Knight or Silksong save found on this console. Play one of them once, then open CherrySync again.");
    } else {
        readSwitchSummary();
        overlay("SEARCHING", "Looking for CherrySync on the PC...", false);
        if (!findPc()) setStatus(true, g_myIp ? "PC not found. Open CherrySync on the PC, then press X. Or press \xE2\x88\x92 to type its address."
                                                : "This Switch is not connected to Wi-Fi.");
    }
    drawScreen(); gfxPresent();
    while (appletMainLoop()) {
        u64 k = waitButtons(HidNpadButton_A | HidNpadButton_Y | HidNpadButton_X | HidNpadButton_L | HidNpadButton_R | HidNpadButton_B |
                            HidNpadButton_Plus | HidNpadButton_Minus);
        if (k & HidNpadButton_Plus) break;
        if (g_userCount == 0) continue;
        g_status[0] = 0;
        if ((k & HidNpadButton_R) && g_userCount > 1) { g_user = (g_user + 1) % g_userCount; readSwitchSummary(); }
        if ((k & HidNpadButton_B) && otherGame() >= 0) {   // the other game: its users, its save, and the PC's slots for it
            g_game = otherGame(); findUsers(); readSwitchSummary();
            memset(g_pcSlots, 0, sizeof g_pcSlots); g_pcWarn[0] = 0;
            if (g_havePc && !refreshPc()) setStatus(true, "The PC stopped answering. Press X to search again.");
        }
        if (k & HidNpadButton_L) { backupsScreen(); if (g_havePc) helloAt(g_pc, 3000); }
        if (k & HidNpadButton_X) {
            overlay("SEARCHING", "Looking for CherrySync on the PC...", false);
            readSwitchSummary();
            if (!refreshPc()) setStatus(true, "PC not found. Open CherrySync on the PC, then press X. Or press \xE2\x88\x92 to type its address.");
        }
        if (k & HidNpadButton_Minus) askPcIp();
        if (k & (HidNpadButton_A | HidNpadButton_Y)) {
            bool push = k & HidNpadButton_A;
            if (!g_havePc) setStatus(true, "No PC connected. Open CherrySync on the PC, then press X.");
            else if (!refreshPc()) setStatus(true, "The PC stopped answering. Press X to search again.");
            else if (push && !g_swRead) setStatus(true, "Could not read the Switch save.");
            else {
                bool any = false; for (int s = 1; s <= 4; s++) any |= (push ? g_sw : g_pcSlots)[s].have;
                if (!any) setStatus(true, push ? "The Switch has no save slots to send." : "The PC has no save slots to send.");
                else {   // which save, into which slot, then one last question
                    const Slot *from = push ? g_sw : g_pcSlots, *to = push ? g_pcSlots : g_sw;
                    const char *sName = push ? "Switch" : "PC", *dName = push ? "PC" : "Switch";
                    int src = pickSource(from, push ? "SWITCH" : "PC");
                    int dst = src ? pickDest(&from[src], to, dName) : 0;
                    if (dst) {
                        char body[900], what[48]; snprintf(what, sizeof what, "The %s's slot %d", sName, src);
                        const char *title = confirmText(body, sizeof body, &from[src], what, &to[dst], dst, dName);
                        overlay(title, body, true);
                        if (waitButtons(HidNpadButton_A | HidNpadButton_B | HidNpadButton_Plus) & HidNpadButton_A) {
                            if (push) doPush(src, dst); else receive(SRC_PC, NULL, NULL, src, dst);
                            if (g_havePc) helloAt(g_pc, 3000);
                        }
                    }
                }
            }
        }
        drawScreen(); gfxPresent();
    }
    nifmExit(); socketExit(); pminfoExit(); pmdmntExit(); accountExit();
    gfxExit();
    return 0;
}
