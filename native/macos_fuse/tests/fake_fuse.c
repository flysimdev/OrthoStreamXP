#include "../darwin_fuse_abi.h"
#include <assert.h>
#include <errno.h>
#include <fcntl.h>
#include <pthread.h>
#include <stdbool.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mount.h>
#include <unistd.h>

struct fuse_chan {
    char path[1024];
    struct statfs volume;
    bool visible, wake, joined;
};

struct fuse {
    struct fuse_chan *channel;
    struct fuse_operations ops;
    void *context;
};

static pthread_mutex_t lock = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t changed = PTHREAD_COND_INITIALIZER;
static struct fuse_chan *channels[8];
static _Thread_local struct fuse_context caller;
static int next_id;
static bool unblock __attribute__((unused));

static bool scenario(const struct fuse_chan *ch, const char *name)
{
    return strcmp(strrchr(ch->path, '/') + 1, name) == 0;
}

int fuse_version(void)
{
#ifdef WRONG_API
    return 30;
#else
    return 29;
#endif
}

#ifdef TEST_MACFUSE
void *fuse_chan_disk(struct fuse_chan *channel) { return channel; }
#else
int fuse_chan_monitor_fd(struct fuse_chan *channel) { return channel ? 1 : -1; }
#endif

struct fuse_context *fuse_get_context(void) { return &caller; }

struct fuse_chan *fuse_mount(const char *path, struct fuse_args *args)
{
    assert(args->argc == 3 && !args->allocated);
    assert(!strcmp(args->argv[0], "orthostreamxp") && !strcmp(args->argv[1], "-o"));
#ifdef TEST_MACFUSE
    assert(!strcmp(args->argv[2], "ro,direct_io,nolocalcaches,nobrowse,noappledouble,noapplexattr,fsname=OrthoStreamXP,"
        "volname=OrthoStreamXP,entry_timeout=0,attr_timeout=0,negative_timeout=0"));
#else
    assert(!strcmp(args->argv[2], getenv("OSXP_TEST_SMB")
        ? "backend=smb,ro,noattrcache,nonamedattr,nobrowse,volname=OrthoStreamXP"
        : "backend=nfs,ro,noattrcache,nonamedattr,nobrowse,volname=OrthoStreamXP"));
#endif
    args->argv = calloc(2, sizeof(char *));
    assert(args->argv);
    args->argv[0] = strdup("mutated");
    args->argc = args->allocated = 1;
    if (strstr(path, "/mount-fail")) { errno = EPERM; return NULL; }
    struct fuse_chan *ch = calloc(1, sizeof(*ch));
    assert(ch);
    assert(snprintf(ch->path, sizeof(ch->path), "%s", path) < (int)sizeof(ch->path));
    assert(snprintf(ch->volume.f_mntonname, sizeof(ch->volume.f_mntonname), "%s", path) < (int)sizeof(ch->volume.f_mntonname));
    ch->volume.f_owner = geteuid();
    ch->volume.f_flags = MNT_RDONLY;
#ifdef TEST_MACFUSE
    strcpy(ch->volume.f_fstypename, "macfuse");
    strcpy(ch->volume.f_mntfromname, "OrthoStreamXP");
#else
    strcpy(ch->volume.f_fstypename, getenv("OSXP_TEST_SMB") ? "smbfs" : "nfs");
    strcpy(ch->volume.f_mntfromname, getenv("OSXP_TEST_SMB") ? "//user@localhost/scenery" : "fuse-t:/OrthoStreamXP");
#endif
    pthread_mutex_lock(&lock);
    ch->volume.f_fsid.val[0] = ++next_id;
    size_t index = 0;
    while (index < 8 && channels[index]) index++;
    assert(index < 8);
    channels[index] = ch;
    pthread_mutex_unlock(&lock);
    return ch;
}

void fuse_opt_free_args(struct fuse_args *args)
{
    assert(args->argc == 1 && args->allocated);
    free(args->argv[0]);
    free(args->argv);
    *args = (struct fuse_args)FUSE_ARGS_INIT(0, NULL);
}

struct fuse *fuse_new(struct fuse_chan *ch, struct fuse_args *args,
    const struct fuse_operations *ops, size_t size, void *ctx)
{
    assert(args->argc == 1 && !strcmp(args->argv[0], "mutated"));
    assert(size == sizeof(*ops) && !ops->monitor && !ops->reserved00);
    if (scenario(ch, "new-fail")) { errno = ENOMEM; return NULL; }
    struct fuse *fuse = calloc(1, sizeof(*fuse));
    assert(fuse);
    *fuse = (struct fuse){ch, *ops, ctx};
    return fuse;
}

static int fill(void *ctx, const char *name, const struct stat *stat, off_t next)
{
    (void)ctx;
    assert(!strcmp(name, ".") && next == 1);
    assert(S_ISDIR(stat->st_mode));
    return 1;
}

static void exercise_callbacks(struct fuse *fuse)
{
    const struct fuse_operations *ops = &fuse->ops;
    struct stat st;
    struct statvfs geometry;
    struct fuse_file_info file = {.keep_cache = 1};
    assert(ops->getattr("/file", &st) == 0 && S_ISREG(st.st_mode) && (st.st_mode & 0777) == 0444);
    assert(st.st_size == 513 && st.st_blocks == 2 && st.st_uid == geteuid());
    assert(st.st_birthtimespec.tv_sec == -1 && st.st_birthtimespec.tv_nsec == 999999900);
    assert(st.st_mtimespec.tv_sec == 1 && st.st_mtimespec.tv_nsec == 100);
    assert(ops->access("/file", W_OK) == -EROFS && ops->access("/file", X_OK) == -EACCES);
    assert(ops->statfs("/", &geometry) == 0 && geometry.f_blocks * geometry.f_bsize == 1ULL << 40);
    for (size_t i = 0; i < 6; i++) {
        const int modes[] = {O_WRONLY, O_RDWR, O_CREAT, O_APPEND, O_TRUNC, O_RDWR | O_APPEND};
        file.flags = modes[i];
        assert(ops->open("/file", &file) == -EROFS && !file.fh);
    }
    file.flags = O_RDONLY;
    assert(!ops->open("/file", &file) && file.fh == 7 && file.direct_io && !file.keep_cache);
    assert(((unsigned char *)&file)[20] == 1);
    assert(!ops->fgetattr(NULL, &st, &file));
    char buffer[3] = {0};
    assert(ops->read(NULL, buffer, 1, -1, &file) == -EINVAL);
    assert(ops->read(NULL, buffer, (size_t)INT32_MAX + 1, 0, &file) == -EOVERFLOW);
    assert(ops->read(NULL, buffer, 1, 3, &file) == 1 && buffer[0] == 'x' && buffer[1] == 0);
    assert(!ops->flush(NULL, &file) && !ops->fsync(NULL, 0, &file));
    assert(!ops->release(NULL, &file) && !file.fh && ops->release(NULL, &file) == -EBADF);
    assert(!ops->opendir("/", &file));
    assert(!ops->readdir("/", NULL, fill, 0, &file));
    assert(!ops->fsyncdir(NULL, 0, &file) && !ops->releasedir(NULL, &file));
    assert(ops->getxattr("/file", "name", NULL, 0, 0) == -ENOATTR && !ops->listxattr("/file", NULL, 0));
#define DENIED(call) assert(ops->call == -EROFS)
    DENIED(mknod("", 0, 0)); DENIED(mkdir("", 0)); DENIED(unlink("")); DENIED(rmdir(""));
    DENIED(symlink("", "")); DENIED(rename("", "")); DENIED(link("", "")); DENIED(chmod("", 0));
    DENIED(chown("", 0, 0)); DENIED(truncate("", 0)); DENIED(utime("", NULL));
    DENIED(write("", NULL, 0, 0, &file)); DENIED(setxattr("", "", "", 0, 0, 0)); DENIED(removexattr("", ""));
    DENIED(create("", 0, &file)); DENIED(ftruncate("", 0, &file)); DENIED(utimens("", NULL));
    DENIED(write_buf("", NULL, 0, &file)); DENIED(fallocate("", 0, 0, 0, &file));
    DENIED(renamex("", "", 0)); DENIED(setvolname("")); DENIED(exchange("", "", 0));
    DENIED(setbkuptime("", NULL)); DENIED(setchgtime("", NULL)); DENIED(setcrtime("", NULL));
    DENIED(chflags("", 0)); DENIED(setattr_x("", NULL)); DENIED(fsetattr_x("", NULL, &file));
#undef DENIED
}

#ifndef MISSING_LOOP
int fuse_loop_mt(struct fuse *fuse)
{
    struct fuse_chan *ch = fuse->channel;
    caller.private_data = fuse->context;
    if (!scenario(ch, "missing-init")) {
        assert(fuse->ops.init(NULL) == fuse->context);
        exercise_callbacks(fuse);
    }
    pthread_mutex_lock(&lock);
    if (!scenario(ch, "early-exit")) {
        ch->visible = !scenario(ch, "init-only");
        while (!ch->wake) pthread_cond_wait(&changed, &lock);
    }
    ch->joined = true;
    pthread_mutex_unlock(&lock);
    return 0;
}
#else
__attribute__((unused)) static void keep_callback_fixture(struct fuse *fuse) { exercise_callbacks(fuse); }
#endif

void fuse_exit(struct fuse *fuse)
{
    (void)fuse;
    // Like a real worker blocked in read(), this loop needs a separate transport wakeup.
}

void fuse_chan_destroy(struct fuse_chan *ch)
{
    pthread_mutex_lock(&lock);
    size_t index = 0;
    while (index < 8 && channels[index] != ch) index++;
    assert(index < 8);
    channels[index] = NULL;
    pthread_mutex_unlock(&lock);
    free(ch);
}

void fuse_unmount(const char *path, struct fuse_chan *ch)
{
    (void)path;
#ifdef TEST_MACFUSE
    if (scenario(ch, "new-fail")) fuse_chan_destroy(ch);
#else
    pthread_mutex_lock(&lock);
    if (scenario(ch, "stuck"))
        while (!unblock) pthread_cond_wait(&changed, &lock);
    ch->visible = false;
    ch->wake = true;
    pthread_cond_broadcast(&changed);
    pthread_mutex_unlock(&lock);
#endif
}

void fuse_destroy(struct fuse *fuse)
{
    assert(fuse->channel->joined);
    fuse->ops.destroy(fuse->context);
    fuse_chan_destroy(fuse->channel);
    free(fuse);
}

int fixture_volume(const char *path, struct statfs *out, int action)
{
    int result = 0;
    pthread_mutex_lock(&lock);
    for (size_t i = 0; i < 8; i++) {
        struct fuse_chan *ch = channels[i];
        if (!ch || strcmp(ch->path, path)) continue;
        if (!ch->visible && action != 2) break;
        if (action == 0) {
            *out = ch->volume;
            result = 1;
        } else {
            if (action == 1 && scenario(ch, "needs-force")) {
                result = -EBUSY;
                break;
            }
            ch->visible = false;
#ifdef TEST_MACFUSE
            ch->wake = true;
            pthread_cond_broadcast(&changed);
#endif
        }
        break;
    }
    pthread_mutex_unlock(&lock);
    return result;
}

void fixture_unblock(void)
{
    pthread_mutex_lock(&lock);
    unblock = true;
    pthread_cond_broadcast(&changed);
    pthread_mutex_unlock(&lock);
}
