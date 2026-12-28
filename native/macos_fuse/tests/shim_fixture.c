#include "../fuse_shim.h"
#include <assert.h>
#include <dlfcn.h>
#include <errno.h>
#include <pthread.h>
#include <stdbool.h>
#include <stdatomic.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mount.h>
#include <sys/stat.h>
#include <unistd.h>

static int (*fixture_volume)(const char *, struct statfs *, int);
static atomic_int ended;
static pthread_t main_thread;

int osxp_test_volume(const char *path, struct statfs *volume)
{
    if (strstr(path, "/foreign")) {
        memset(volume, 0, sizeof(*volume));
        strcpy(volume->f_fstypename, "foreign");
        return 1;
    }
    return fixture_volume(path, volume, 0);
}

int osxp_test_probe(const char *path, struct statfs *volume)
{
    if (strstr(path, "/failed-probe")) return -EACCES;
    return fixture_volume(path, volume, 0) == 1 ? 0 : -ENOENT;
}

int osxp_test_detach(const char *path, bool force)
{
    return fixture_volume(path, NULL, force ? 2 : 1);
}

static int32_t stat_cb(void *ctx, const char *path, uint64_t fh, osxp_meta *out)
{
    assert(ctx == &ended && !pthread_equal(main_thread, pthread_self()));
    assert((path && !strcmp(path, "/file")) || fh == 7);
    *out = (osxp_meta){.size = 513, .created_ticks = -1, .written_ticks = 10000001};
    return 0;
}

static int32_t open_cb(void *ctx, const char *path, uint32_t directory, uint64_t *fh)
{
    assert(ctx == &ended && !strcmp(path, directory ? "/" : "/file"));
    *fh = directory ? 8 : 7;
    return 0;
}

static int32_t read_cb(void *ctx, uint64_t fh, int64_t offset, uint8_t *dst, uint32_t len)
{
    assert(ctx == &ended && fh == 7 && offset == 3 && len == 1);
    *dst = 'x';
    return 1;
}

static int32_t list_cb(void *ctx, uint64_t fh, int64_t offset, void *sink, osxp_emit emit)
{
    assert(ctx == &ended && fh == 8 && offset == 0);
    osxp_meta meta = {.directory = 1};
    assert(emit(sink, ".", &meta, 1) == 1);
    return 0;
}

static int32_t close_cb(void *ctx, uint64_t fh)
{
    assert(ctx == &ended && (fh == 7 || fh == 8));
    return 0;
}

static void ended_cb(void *ctx, int32_t status)
{
    assert(ctx == &ended && status == 0 && !pthread_equal(main_thread, pthread_self()));
    atomic_fetch_add(&ended, 1);
}

static const osxp_callbacks callbacks = {1, sizeof(callbacks), stat_cb, open_cb, read_cb, list_cb, close_cb, ended_cb};

static osxp_session *mount_case(const char *parent, const char *name, int expected, char *path)
{
    char report[2048];
    assert(snprintf(path, 1024, "%s/%s", parent, name) < 1024);
    osxp_session *session = NULL;
    int result = osxp_fuse_mount(path, "OrthoStreamXP", 2, &callbacks, &ended, &session, report, sizeof(report));
    if (result != expected) fprintf(stderr, "%s: expected %d, got %d: %s\n", name, expected, result, report);
    assert(result == expected);
    assert((result == 0) == (session != NULL));
    if (result != 0) assert(report[0] != 0);
    return session;
}

int main(int argc, char **argv)
{
    assert(argc == 3);
    int expected = atoi(argv[2]);
    char report[2048];
    char short_report[2] = {'x', 'x'};
    const char *library = getenv("ORTHOSTREAMXP_FUSE_LIB");
    assert(library);
    assert(osxp_fuse_detect(short_report, sizeof(short_report)) == expected && short_report[1] == 0);
    assert(osxp_fuse_detect(report, sizeof(report)) == expected && report[0]);
    if (!expected) {
        assert(strstr(report, argv[1]));
        return 0;
    }
    void *fake = dlopen(library, RTLD_NOW | RTLD_LOCAL | RTLD_FIRST);
    assert(fake);
    fixture_volume = dlsym(fake, "fixture_volume");
    void (*unblock)(void) = dlsym(fake, "fixture_unblock");
    assert(fixture_volume && unblock);

    main_thread = pthread_self();
    char root[1024], a[1024], b[1024];
    assert(realpath(argv[1], root));
    mount_case(root, "foreign", -EBUSY, a);
    assert(access(a, F_OK) == -1 && errno == ENOENT);
    assert(snprintf(a, sizeof(a), "%s/existing", root) < (int)sizeof(a));
    assert(mkdir(a, 0700) == 0);
    mount_case(root, "existing", -EEXIST, a);
    assert(snprintf(b, sizeof(b), "%s/unrelated", a) < (int)sizeof(b));
    FILE *occupant = fopen(b, "w");
    assert(occupant);
    fclose(occupant);
    mount_case(root, "existing", -EEXIST, a);
    assert(unlink(b) == 0 && rmdir(a) == 0);
    occupant = fopen(a, "w");
    assert(occupant);
    fclose(occupant);
    mount_case(root, "existing", -EEXIST, a);
    assert(unlink(a) == 0);
    assert(symlink("missing", a) == 0);
    mount_case(root, "existing", -EEXIST, a);
    assert(unlink(a) == 0);
    mount_case(root, "mount-fail", -EPERM, a);
    assert(access(a, F_OK) == -1 && errno == ENOENT);
    mount_case(root, "new-fail", -ENOMEM, a);
    mount_case(root, "early-exit", -EIO, a);
    mount_case(root, "missing-init", -ETIMEDOUT, a);
    mount_case(root, "failed-probe", -EACCES, a);
    mount_case(root, "no-parent/mount", -ENOENT, a);
    if (expected == 1) mount_case(root, "init-only", -ETIMEDOUT, a);

    osxp_session *first = mount_case(root, "first", 0, a);
    osxp_session *second = mount_case(root, "second", 0, b);
    assert(osxp_fuse_unmount(first) == 0);
    struct statfs mounted;
    assert(fixture_volume(b, &mounted, 0) == 1);
    assert(osxp_fuse_unmount(second) == 0);
    assert(access(a, F_OK) == -1 && errno == ENOENT);
    assert(access(b, F_OK) == -1 && errno == ENOENT);

    osxp_session *preserve = mount_case(root, "preserve", 0, a);
    assert(snprintf(b, sizeof(b), "%s/unrelated", a) < (int)sizeof(b));
    FILE *file = fopen(b, "w");
    assert(file);
    fclose(file);
    assert(osxp_fuse_unmount(preserve) == -ENOTEMPTY);
    assert(access(b, F_OK) == 0 && unlink(b) == 0);
    assert(osxp_fuse_unmount(preserve) == 0);

    osxp_session *replaced = mount_case(root, "replaced", 0, a);
    assert(snprintf(b, sizeof(b), "%s/original", root) < (int)sizeof(b));
    assert(rename(a, b) == 0 && mkdir(a, 0700) == 0);
    assert(osxp_fuse_unmount(replaced) == -ESTALE);
    assert(rmdir(a) == 0 && rename(b, a) == 0);
    assert(osxp_fuse_unmount(replaced) == 0);

    if (expected == 2) {
        osxp_session *force = mount_case(root, "needs-force", 0, a);
        assert(osxp_fuse_unmount(force) == 0);
        assert(access(a, F_OK) == -1 && errno == ENOENT);
    } else {
        osxp_session *stuck = mount_case(root, "stuck", 0, a);
        assert(osxp_fuse_unmount(stuck) == -ETIMEDOUT);
        unblock();
        assert(osxp_fuse_unmount(stuck) == 0);
    }
    assert(atomic_load(&ended) >= 4);
    assert(osxp_fuse_unmount(NULL) == 0);
    return 0;
}
