// Draws the Switch app's screens into pictures on a PC, with made-up saves, so layout changes can be looked at
// without a console. It compiles the real main.c and gfx.c against stub/switch.h; see preview.sh.
//   preview <outDir>     writes main.bmp, pick.bmp, confirm.bmp, backups.bmp, nopc.bmp, waking.bmp
#define _GNU_SOURCE
#include "stub/switch.h"
u8 nx_fb[1280 * 720 * 4];
u64 nx_keys[64]; int nx_keyCount = 0, nx_keyPos = 0;

#define main app_main
#include "../source/main.c"
#undef main

static const char *g_out = ".";
static void shot(const char *name) {   // 24-bit BMP of what was last put on the screen
    char p[512]; snprintf(p, sizeof p, "%s/%s.bmp", g_out, name);
    FILE *f = (fopen)(p, "wb"); if (!f) { printf("cannot write %s\n", p); return; }
    u32 size = 54 + SCR_W * SCR_H * 3; u8 h[54] = { 'B', 'M' };
    memcpy(h + 2, &size, 4); h[10] = 54; h[14] = 40; u32 w = SCR_W; s32 hh = -SCR_H; memcpy(h + 18, &w, 4); memcpy(h + 22, &hh, 4);
    h[26] = 1; h[28] = 24;
    fwrite(h, 1, 54, f);
    for (int i = 0; i < SCR_W * SCR_H; i++) { u8 *q = nx_fb + i * 4; u8 bgr[3] = { q[2], q[1], q[0] }; fwrite(bgr, 1, 3, f); }
    fclose(f); printf("wrote %s\n", p);
}
static void keys(int n, ...) { va_list ap; va_start(ap, n); nx_keyCount = n; nx_keyPos = 0; for (int i = 0; i < n; i++) nx_keys[i] = va_arg(ap, int); va_end(ap); }
static Slot mk(double pct, double hours, const char *area, unsigned long long hash, int masks, int geo, int third, const char *when) {
    Slot s = { .have = true, .pct = pct, .hours = hours, .hash = hash, .masks = masks, .rosaries = geo, .shards = third };
    snprintf(s.ver, sizeof s.ver, "1.5.12620"); snprintf(s.area, sizeof s.area, "%s", area); snprintf(s.when, sizeof s.when, "%s", when);
    return s;
}

int main(int argc, char **argv) {
    if (argc > 1) g_out = argv[1];
    if (!gfxInit()) { printf("could not load romfs (set NX_ROMFS to switch/romfs)\n"); return 1; }
    loadAreas();
    g_gameHas[0] = g_gameHas[1] = true; g_game = 1;
    g_userCount = 1; snprintf(g_users[0].nick, sizeof g_users[0].nick, "Player"); g_swRead = true;
    g_myIp = inet_addr("192.168.1.20");
    g_sw[1] = mk(30, 14.9175, "City of Tears", 0xAA, 6, 961, 121, "");
    g_sw[2] = mk(18, 8.3414, "Fungal Wastes", 0xBB, 5, 0, 0, "");
    g_pcSlots[1] = mk(18, 8.3414, "Fungal Wastes", 0xBB, 5, 0, 0, "2026-12-12 17:03");
    g_pcSlots[2] = mk(1, 0.2809, "Forgotten Crossroads", 0xCC, 5, 0, 0, "2026-11-30 11:47");
    g_pcSlots[3] = mk(30, 14.9175, "City of Tears", 0xAA, 6, 961, 121, "2026-12-13 11:55");
    g_havePc = true; snprintf(g_pcName, sizeof g_pcName, "MY-PC  \xC2\xB7  192.168.1.10");

    drawScreen(); gfxPresent(); shot("main");
    setStatus(false, "PC slot 3 is now 30%%, 14h 55m 03s (v1.5.12620).\nSteam achievements: 3 new (PROTECTED, MANTIS_LORDS, SOULFUL), 8 total.\nIf Steam asks about a cloud conflict, choose the LOCAL save.");
    drawScreen(); gfxPresent(); shot("status"); g_status[0] = 0;
    // the footer with its fewest hints (one game, one user) and its most (two users, the other game's long name)
    g_gameHas[0] = false; drawScreen(); gfxPresent(); shot("hints-few"); g_gameHas[0] = true;
    g_userCount = 2; g_game = 0; drawScreen(); gfxPresent(); shot("hints-most"); g_userCount = 1; g_game = 1;

    keys(1, HidNpadButton_B); pickDest(&g_sw[1], g_pcSlots, "PC"); shot("pick");
    keys(1, HidNpadButton_B); pickSource(g_sw, "SWITCH"); shot("picksource");
    char body[900]; const char *title = confirmText(body, sizeof body, &g_sw[1], "The Switch's slot 1", &g_pcSlots[2], 2, "PC");
    overlay(title, body, true); shot("confirm");

    // backups screen: two made-up rows on the SD card and one from the PC
    for (int i = 0; i < 3; i++) {
        Snap *s = addSnap(); s->onPc = s->pcSave = i == 2; s->slot = i == 1 ? 2 : 1;
        snprintf(s->when, sizeof s->when, i == 0 ? "2026-12-13 11:59" : i == 1 ? "2026-12-13 11:55" : "2026-12-13 11:55");
        snprintf(s->label, sizeof s->label, "%s", i == 2 ? "Taken just before the Switch's save replaced it" : "The save that was sent to the PC");
        s->slots[s->slot] = i == 1 ? g_sw[2] : i == 0 ? g_sw[1] : g_pcSlots[2];
    }
    g_pcListOk = true; drawBackups(0, 0); gfxPresent(); shot("backups");

    g_havePc = false; memset(g_pcSlots, 0, sizeof g_pcSlots);
    setStatus(true, "PC not found. Open CherrySync on the PC, then press X. Or press \xE2\x88\x92 to type its address.");
    drawScreen(); gfxPresent(); shot("nopc");
    g_status[0] = 0; wakeOverlay(24); shot("waking");   // the PC did not answer and its hardware address is known
    return 0;
}
