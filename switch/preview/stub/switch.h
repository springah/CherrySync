// Stand-in for libnx's <switch.h>, only for switch/preview: lets main.c and gfx.c compile on a PC so the
// screens can be drawn into a picture. Nothing here works like the console; calls fail or do nothing.
#pragma once
#include <stdint.h>
#include <stdbool.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <dirent.h>
#include <unistd.h>
#include <sys/stat.h>
#include <sys/types.h>

typedef uint8_t u8; typedef uint16_t u16; typedef uint32_t u32; typedef uint64_t u64;
typedef int16_t s16; typedef int32_t s32; typedef int64_t s64; typedef u32 Result;
#define R_FAILED(rc) ((rc) != 0)
#define R_SUCCEEDED(rc) ((rc) == 0)
#define MAKERESULT(m, d) 1u
enum { Module_Libnx = 345, LibnxError_NotFound = 2 };

// romfs:/ and sdmc:/ paths go to folders on the PC (NX_ROMFS, NX_SD); save:/ never opens.
static inline const char *nx_path(const char *p, char *buf, size_t n) {
    const char *romfs = getenv("NX_ROMFS"), *sd = getenv("NX_SD");
    if (!strncmp(p, "romfs:/", 7)) snprintf(buf, n, "%s/%s", romfs ? romfs : "romfs", p + 7);
    else if (!strncmp(p, "sdmc:/", 6)) snprintf(buf, n, "%s/%s", sd ? sd : "nx_sd", p + 6);
    else snprintf(buf, n, "/nonexistent/%s", p);
    return buf;
}
static inline FILE *nx_fopen(const char *p, const char *m) { char b[1024]; return fopen(nx_path(p, b, sizeof b), m); }
static inline DIR *nx_opendir(const char *p) { char b[1024]; return opendir(nx_path(p, b, sizeof b)); }
static inline int nx_stat(const char *p, struct stat *st) { char b[1024]; return stat(nx_path(p, b, sizeof b), st); }
#define fopen(p, m) nx_fopen(p, m)
#define opendir(p) nx_opendir(p)
#define stat(p, st) nx_stat(p, st)
#define mkdir(p, m) 0
#define remove(p) 0
#define rmdir(p) 0

// input: preview.c feeds button presses; when they run out, appletMainLoop() says the app is closing
typedef struct { int unused; } PadState;
enum { HidNpadButton_A = 1 << 0, HidNpadButton_B = 1 << 1, HidNpadButton_X = 1 << 2, HidNpadButton_Y = 1 << 3, HidNpadButton_L = 1 << 6, HidNpadButton_R = 1 << 7,
       HidNpadButton_Plus = 1 << 10, HidNpadButton_Minus = 1 << 11, HidNpadButton_AnyUp = 1 << 13, HidNpadButton_AnyDown = 1 << 15, HidNpadStyleSet_NpadStandard = 0 };
extern u64 nx_keys[]; extern int nx_keyCount, nx_keyPos;
static inline void padConfigureInput(int n, int style) {}
static inline void padInitializeDefault(PadState *p) {}
static inline void padUpdate(PadState *p) {}
static inline u64 padGetButtonsDown(PadState *p) { return nx_keyPos < nx_keyCount ? nx_keys[nx_keyPos++] : 0; }
static inline u64 padGetButtons(PadState *p) { return 0; }
static inline bool appletMainLoop(void) { return nx_keyPos < nx_keyCount; }
static inline void svcSleepThread(s64 ns) {}

// screen: gfx.c copies its picture into nx_fb
typedef struct { int unused; } Framebuffer;
enum { PIXEL_FORMAT_RGBA_8888 = 1 };
extern u8 nx_fb[1280 * 720 * 4];
static inline void *nwindowGetDefault(void) { return NULL; }
static inline Result framebufferCreate(Framebuffer *fb, void *win, u32 w, u32 h, u32 fmt, u32 n) { return 0; }
static inline void framebufferMakeLinear(Framebuffer *fb) {}
static inline void *framebufferBegin(Framebuffer *fb, u32 *stride) { if (stride) *stride = 1280 * 4; return nx_fb; }
static inline void framebufferEnd(Framebuffer *fb) {}
static inline void framebufferClose(Framebuffer *fb) {}
static inline Result romfsInit(void) { return 0; }
static inline void romfsExit(void) {}
static inline void consoleInit(void *c) {}
static inline void consoleUpdate(void *c) {}
static inline void consoleExit(void *c) {}

// everything else: not there
typedef struct { int unused; } FsFileSystem;
typedef struct { u64 uid[2]; } AccountUid;
typedef struct { int unused; } AccountProfile;
typedef struct { char nickname[33]; } AccountProfileBase;
enum { AccountServiceType_System = 1, NifmServiceType_User = 0, TimeType_UserSystemClock = 0, SwkbdType_NumPad = 1 };
typedef struct { u16 year; u8 month, day, hour, minute, second; } TimeCalendarTime;
typedef struct { int unused; } TimeCalendarAdditionalInfo;
typedef struct { int unused; } SwkbdConfig;
static inline Result fsOpen_SaveData(FsFileSystem *fs, u64 tid, AccountUid uid) { return 1; }
static inline int fsdevMountDevice(const char *name, FsFileSystem fs) { return -1; }
static inline void fsFsClose(FsFileSystem *fs) {}
static inline int fsdevUnmountDevice(const char *name) { return 0; }
static inline Result fsdevCommitDevice(const char *name) { return 1; }
static inline Result accountInitialize(int t) { return 0; }
static inline void accountExit(void) {}
static inline Result accountListAllUsers(AccountUid *u, s32 max, s32 *n) { *n = 0; return 1; }
static inline Result accountGetProfile(AccountProfile *p, AccountUid u) { return 1; }
static inline Result accountProfileGet(AccountProfile *p, void *ud, AccountProfileBase *b) { return 1; }
static inline void accountProfileClose(AccountProfile *p) {}
static inline Result timeGetCurrentTime(int type, u64 *t) { return 1; }
static inline Result timeToCalendarTimeWithMyRule(u64 t, TimeCalendarTime *c, TimeCalendarAdditionalInfo *a) { return 1; }
static inline Result pmdmntInitialize(void) { return 0; }
static inline void pmdmntExit(void) {}
static inline Result pminfoInitialize(void) { return 0; }
static inline void pminfoExit(void) {}
static inline Result pmdmntGetApplicationProcessId(u64 *pid) { return 1; }
static inline Result pminfoGetProgramId(u64 *tid, u64 pid) { return 1; }
static inline Result socketInitializeDefault(void) { return 0; }
static inline void socketExit(void) {}
static inline Result nifmInitialize(int t) { return 0; }
static inline void nifmExit(void) {}
static inline Result nifmGetCurrentIpConfigInfo(u32 *ip, u32 *mask, u32 *gw, u32 *d1, u32 *d2) { return 1; }
static inline Result swkbdCreate(SwkbdConfig *c, int n) { return 1; }
static inline void swkbdConfigMakePresetDefault(SwkbdConfig *c) {}
static inline void swkbdConfigSetType(SwkbdConfig *c, int t) {}
static inline void swkbdConfigSetLeftOptionalSymbolKey(SwkbdConfig *c, const char *s) {}
static inline void swkbdConfigSetStringLenMax(SwkbdConfig *c, u32 n) {}
static inline void swkbdConfigSetHeaderText(SwkbdConfig *c, const char *s) {}
static inline void swkbdConfigSetInitialText(SwkbdConfig *c, const char *s) {}
static inline Result swkbdShow(SwkbdConfig *c, char *out, size_t n) { return 1; }
static inline void swkbdClose(SwkbdConfig *c) {}
