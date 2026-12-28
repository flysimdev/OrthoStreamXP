#include "darwin_fuse_abi.h"
#include "fuse_shim.h"

#include <dirent.h>
#include <dlfcn.h>
#include <errno.h>
#include <fcntl.h>
#include <unistd.h>
#include <limits.h>
#include <pthread.h>
#include <spawn.h>
#include <stdbool.h>
#include <stddef.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mount.h>
#include <sys/stat.h>
#include <sys/wait.h>
#include <time.h>

#define ABI_OFFSET(type, field, offset) _Static_assert(offsetof(type, field) == offset, #type "." #field)
_Static_assert(sizeof(osxp_meta) == 40, "osxp_meta");
ABI_OFFSET(osxp_meta, size, 0);
ABI_OFFSET(osxp_meta, created_ticks, 8);
ABI_OFFSET(osxp_meta, accessed_ticks, 16);
ABI_OFFSET(osxp_meta, written_ticks, 24);
ABI_OFFSET(osxp_meta, directory, 32);
ABI_OFFSET(osxp_meta, reserved, 36);
_Static_assert(sizeof(osxp_callbacks) == 56, "osxp_callbacks");
ABI_OFFSET(osxp_callbacks, stat, 8);
ABI_OFFSET(osxp_callbacks, ended, 48);
_Static_assert(sizeof(struct fuse_operations) == 464, "fuse_operations");
ABI_OFFSET(struct fuse_operations, getattr, 0);
ABI_OFFSET(struct fuse_operations, open, 112);
ABI_OFFSET(struct fuse_operations, read, 120);
ABI_OFFSET(struct fuse_operations, release, 152);
ABI_OFFSET(struct fuse_operations, readdir, 208);
ABI_OFFSET(struct fuse_operations, init, 232);
ABI_OFFSET(struct fuse_operations, fgetattr, 272);
ABI_OFFSET(struct fuse_operations, fallocate, 352);
ABI_OFFSET(struct fuse_operations, reserved00, 360);
ABI_OFFSET(struct fuse_operations, renamex, 376);
ABI_OFFSET(struct fuse_operations, fsetattr_x, 456);
_Static_assert(sizeof(struct fuse_file_info) == 40, "fuse_file_info");
ABI_OFFSET(struct fuse_file_info, flags, 0);
ABI_OFFSET(struct fuse_file_info, fh_old, 8);
ABI_OFFSET(struct fuse_file_info, writepage, 16);
ABI_OFFSET(struct fuse_file_info, fh, 24);
ABI_OFFSET(struct fuse_file_info, lock_owner, 32);
_Static_assert(sizeof(struct fuse_context) == 40, "fuse_context");
ABI_OFFSET(struct fuse_context, private_data, 24);
_Static_assert(sizeof(struct stat) == 144, "stat");
ABI_OFFSET(struct stat, st_size, 96);
_Static_assert(sizeof(struct statfs) == 2168, "statfs");
ABI_OFFSET(struct statfs, f_mntonname, 88);
_Static_assert(ENOENT == 2 && EIO == 5 && EBADF == 9 && EACCES == 13 && ENOTDIR == 20 &&
    EISDIR == 21 && EINVAL == 22 && EROFS == 30 && EOVERFLOW == 84, "Darwin errno");

enum { FUSE_T = 1, MACFUSE = 2 };

typedef struct {
    int kind;
    char path[PATH_MAX];
    __typeof__(&fuse_mount) mount;
    __typeof__(&fuse_new) create;
    __typeof__(&fuse_loop_mt) loop;
    __typeof__(&fuse_exit) exit;
    __typeof__(&fuse_unmount) unmount;
    __typeof__(&fuse_destroy) destroy;
    __typeof__(&fuse_get_context) context;
    __typeof__(&fuse_opt_free_args) free_args;
    void (*destroy_channel)(struct fuse_chan *);
} backend;

static pthread_mutex_t loader_lock = PTHREAD_MUTEX_INITIALIZER;
static backend selected;

static bool same_image(void *symbol, const char *path)
{
    Dl_info info;
    char image[PATH_MAX];
    return symbol && dladdr(symbol, &info) && info.dli_fname &&
        realpath(info.dli_fname, image) && strcmp(image, path) == 0;
}

static int load(const char *path, char *diagnostic, size_t capacity)
{
    char resolved[PATH_MAX];
    if (!realpath(path, resolved)) {
        snprintf(diagnostic, capacity, "%s: %s", path, strerror(errno));
        return 0;
    }
    void *library = dlopen(resolved, RTLD_NOW | RTLD_LOCAL | RTLD_FIRST);
    if (!library) {
        snprintf(diagnostic, capacity, "%s: %s", path, dlerror());
        return 0;
    }

    backend candidate = {0};
    const char *problem = NULL;
#define RESOLVE(dst, name) do { \
    void *symbol = dlsym(library, #name); \
    if (!same_image(symbol, resolved)) { problem = "missing or foreign symbol " #name; goto invalid; } \
    (dst) = (__typeof__(dst))symbol; \
} while (0)
    __typeof__(&fuse_version) version;
    RESOLVE(version, fuse_version);
    if (version() != 29) {
        problem = "requires libfuse API 29";
        goto invalid;
    }
    RESOLVE(candidate.mount, fuse_mount);
    RESOLVE(candidate.create, fuse_new);
    RESOLVE(candidate.loop, fuse_loop_mt);
    RESOLVE(candidate.exit, fuse_exit);
    RESOLVE(candidate.unmount, fuse_unmount);
    RESOLVE(candidate.destroy, fuse_destroy);
    RESOLVE(candidate.context, fuse_get_context);
    RESOLVE(candidate.free_args, fuse_opt_free_args);
#undef RESOLVE
    bool monitor = same_image(dlsym(library, "fuse_chan_monitor_fd"), resolved);
    bool disk = same_image(dlsym(library, "fuse_chan_disk"), resolved);
    if (monitor == disk) {
        problem = "unrecognized or ambiguous Darwin libfuse backend";
        goto invalid;
    }
    void *channel_destroy = dlsym(library, "fuse_chan_destroy");
    if (same_image(channel_destroy, resolved))
        candidate.destroy_channel = (__typeof__(candidate.destroy_channel))channel_destroy;
    candidate.kind = monitor ? FUSE_T : MACFUSE;
    memcpy(candidate.path, resolved, strlen(resolved) + 1);
    selected = candidate;
    // Hold the successful image for process life; libfuse can have its own transport threads.
    return selected.kind;

invalid:
    snprintf(diagnostic, capacity, "%s: %s", path, problem);
    dlclose(library);
    return 0;
}

static const char *backend_name(int kind)
{
    return kind == FUSE_T ? "FUSE-T" : "macFUSE";
}

int32_t osxp_fuse_detect(char *name, uint32_t cap)
{
    static const char *const paths[] = {
        "/usr/local/lib/libfuse-t.dylib",
        "/opt/homebrew/lib/libfuse-t.dylib",
        "/Library/Frameworks/fuse_t.framework/fuse_t",
        "/usr/local/lib/libfuse.2.dylib",
        "/usr/local/lib/libfuse.dylib",
    };
    char diagnostic[2048] = "";
    pthread_mutex_lock(&loader_lock);
    const char *override = getenv("ORTHOSTREAMXP_FUSE_LIB");
    if (!selected.kind && override) {
        if (override[0] == '/')
            load(override, diagnostic, sizeof(diagnostic));
        else
            snprintf(diagnostic, sizeof(diagnostic), "ORTHOSTREAMXP_FUSE_LIB must be an absolute libfuse 2 path");
    } else if (!selected.kind) {
        for (size_t i = 0; i < sizeof(paths) / sizeof(paths[0]); ++i) {
            struct stat candidate;
            if (lstat(paths[i], &candidate) != 0 && (errno == ENOENT || errno == ENOTDIR)) continue;
            if (load(paths[i], diagnostic, sizeof(diagnostic))) break;
        }
    }
    int kind = selected.kind;
    if (name && cap) snprintf(name, cap, "%s", kind ? backend_name(kind) : diagnostic);
    pthread_mutex_unlock(&loader_lock);
    return kind;
}

typedef struct {
    osxp_callbacks callbacks;
    void *ctx;
    pthread_mutex_t lock;
    pthread_cond_t changed;
    uint32_t permits;
    bool initialized;
    bool stopping;
    bool destroyed;
} callbacks_state;

typedef struct {
    pthread_t thread;
    bool started, done;
    int status;
} worker;

struct osxp_session {
    callbacks_state work;
    char path[PATH_MAX], parent[PATH_MAX], leaf[NAME_MAX + 1], label[32];
    int parent_fd;
    struct stat parent_identity, directory_identity;
    struct statfs volume;
    bool owned, volume_observed, smb, loop_ended, exit_requested;
    const char *stage, *transport_stage;
    struct fuse_chan *channel;
    struct fuse *fuse;
    worker start, loop, probe, normal, forced, vendor;
};

static callbacks_state *context(void)
{
    struct fuse_context *ctx = selected.context();
    osxp_session *session = ctx ? ctx->private_data : NULL;
    return session ? &session->work : NULL;
}

static int enter(callbacks_state *work)
{
    if (!work) return -EIO;
    pthread_mutex_lock(&work->lock);
    while (!work->permits && !work->stopping)
        pthread_cond_wait(&work->changed, &work->lock);
    bool stopped = work->stopping;
    if (!stopped) --work->permits;
    pthread_mutex_unlock(&work->lock);
    return stopped ? -EIO : 0;
}

static int leave(callbacks_state *work, int result)
{
    pthread_mutex_lock(&work->lock);
    ++work->permits;
    pthread_cond_broadcast(&work->changed);
    pthread_mutex_unlock(&work->lock);
    return result;
}

static void *scenery_init(struct fuse_conn_info *conn)
{
    (void)conn;
    struct fuse_context *ctx = selected.context();
    osxp_session *session = ctx ? ctx->private_data : NULL;
    if (session) {
        callbacks_state *work = &session->work;
        pthread_mutex_lock(&work->lock);
        work->initialized = true;
        pthread_cond_broadcast(&work->changed);
        pthread_mutex_unlock(&work->lock);
    }
    return session;
}

static void scenery_destroy(void *private_data)
{
    osxp_session *session = private_data;
    if (!session) return;
    pthread_mutex_lock(&session->work.lock);
    session->work.destroyed = true;
    pthread_cond_broadcast(&session->work.changed);
    pthread_mutex_unlock(&session->work.lock);
}

static struct timespec unix_ticks(int64_t ticks)
{
    int64_t sec = ticks / 10000000;
    int64_t remainder = ticks % 10000000;
    if (remainder < 0) {
        --sec;
        remainder += 10000000;
    }
    return (struct timespec){.tv_sec = sec, .tv_nsec = remainder * 100};
}

static void native_stat(struct stat *st, const osxp_meta *meta)
{
    memset(st, 0, sizeof(*st));
    st->st_mode = meta->directory ? S_IFDIR | 0555 : S_IFREG | 0444;
    st->st_nlink = meta->directory ? 2 : 1;
    st->st_uid = geteuid();
    st->st_gid = getegid();
    st->st_size = meta->size;
    st->st_blocks = meta->size / 512 + (meta->size % 512 != 0);
    st->st_blksize = 4096;
    st->st_birthtimespec = unix_ticks(meta->created_ticks);
    st->st_atimespec = unix_ticks(meta->accessed_ticks);
    st->st_mtimespec = st->st_ctimespec = unix_ticks(meta->written_ticks);
}

static int scenery_stat(const char *path, uint64_t fh, osxp_meta *meta)
{
    callbacks_state *work = context();
    int result = enter(work);
    if (result) return result;
    return leave(work, work->callbacks.stat(work->ctx, path, fh, meta));
}

static int scenery_getattr(const char *path, struct stat *st)
{
    osxp_meta meta = {0};
    memset(st, 0, sizeof(*st));
    int result = scenery_stat(path, 0, &meta);
    if (!result) native_stat(st, &meta);
    return result;
}

static int scenery_fgetattr(const char *path, struct stat *st, struct fuse_file_info *fi)
{
    osxp_meta meta = {0};
    memset(st, 0, sizeof(*st));
    if (!fi || !fi->fh) return -EBADF;
    int result = scenery_stat(path, fi->fh, &meta);
    if (!result) native_stat(st, &meta);
    return result;
}

static int open_kind(const char *path, struct fuse_file_info *fi, uint32_t directory)
{
    if (!fi) return -EINVAL;
    fi->fh = 0;
    if ((fi->flags & O_ACCMODE) != O_RDONLY || fi->flags & (O_CREAT | O_TRUNC | O_APPEND)) return -EROFS;
    callbacks_state *work = context();
    int result = enter(work);
    if (result) return result;
    uint64_t fh = 0;
    result = work->callbacks.open(work->ctx, path, directory, &fh);
    if (!result) {
        fi->fh = fh;
        if (!directory) {
            fi->direct_io = 1;
            fi->keep_cache = 0;
        }
    }
    return leave(work, result);
}

static int scenery_open(const char *path, struct fuse_file_info *fi) { return open_kind(path, fi, 0); }
static int scenery_opendir(const char *path, struct fuse_file_info *fi) { return open_kind(path, fi, 1); }

static int scenery_read(const char *path, char *buffer, size_t length, off_t offset, struct fuse_file_info *fi)
{
    (void)path;
    if (length > INT_MAX) return -EOVERFLOW;
    if (offset < 0 || (!buffer && length)) return -EINVAL;
    if (!fi || !fi->fh) return -EBADF;
    callbacks_state *work = context();
    int result = enter(work);
    if (result) return result;
    return leave(work, work->callbacks.read(work->ctx, fi->fh, offset, (uint8_t *)buffer, (uint32_t)length));
}

struct directory_sink {
    void *buffer;
    fuse_fill_dir_t fill;
};

static int32_t scenery_emit(void *opaque, const char *name, const osxp_meta *meta, int64_t next)
{
    struct directory_sink *sink = opaque;
    struct stat st;
    native_stat(&st, meta);
    return sink->fill(sink->buffer, name, &st, next);
}

static int scenery_readdir(const char *path, void *buffer, fuse_fill_dir_t fill, off_t offset, struct fuse_file_info *fi)
{
    (void)path;
    if (offset < 0 || !fill) return -EINVAL;
    if (!fi || !fi->fh) return -EBADF;
    callbacks_state *work = context();
    int result = enter(work);
    if (result) return result;
    struct directory_sink sink = {buffer, fill};
    return leave(work, work->callbacks.list(work->ctx, fi->fh, offset, &sink, scenery_emit));
}

static int scenery_close(const char *path, struct fuse_file_info *fi)
{
    (void)path;
    callbacks_state *work = context();
    if (!work) return -EIO;
    if (!fi || !fi->fh) return -EBADF;
    uint64_t fh = fi->fh;
    fi->fh = 0;
    return work->callbacks.close(work->ctx, fh);
}

static int scenery_flush(const char *path, struct fuse_file_info *fi)
{
    (void)path;
    (void)fi;
    return 0;
}

static int scenery_sync(const char *path, int data, struct fuse_file_info *fi)
{
    (void)data;
    return scenery_flush(path, fi);
}

static int scenery_access(const char *path, int mode)
{
    if (mode & ~(R_OK | W_OK | X_OK)) return -EINVAL;
    osxp_meta meta = {0};
    int result = scenery_stat(path, 0, &meta);
    if (result) return result;
    if (mode & W_OK) return -EROFS;
    if ((mode & X_OK) && !meta.directory) return -EACCES;
    return 0;
}

static int scenery_statfs(const char *path, struct statvfs *info)
{
    (void)path;
    memset(info, 0, sizeof(*info));
    info->f_bsize = info->f_frsize = 512;
    info->f_blocks = 1ULL << 31;
    info->f_bfree = info->f_bavail = 1ULL << 30;
    info->f_flag = ST_RDONLY;
    info->f_namemax = 255;
    return 0;
}

static int scenery_getxattr(const char *path, const char *name, char *value, size_t size, uint32_t position)
{
    (void)path;
    (void)name;
    (void)value;
    (void)size;
    (void)position;
    return -ENOATTR;
}

static int scenery_listxattr(const char *path, char *list, size_t size)
{
    (void)path;
    (void)list;
    (void)size;
    return 0;
}

/* Centralize the read-only response while letting the compiler check every signature. */
#define RO __attribute__((unused))
static int deny_path(RO const char *path) { return -EROFS; }
static int deny_paths(RO const char *first, RO const char *second) { return -EROFS; }
static int deny_mknod(RO const char *path, RO mode_t mode, RO dev_t device) { return -EROFS; }
static int deny_mode(RO const char *path, RO mode_t mode) { return -EROFS; }
static int deny_chown(RO const char *path, RO uid_t uid, RO gid_t gid) { return -EROFS; }
static int deny_truncate(RO const char *path, RO off_t size) { return -EROFS; }
static int deny_utime(RO const char *path, RO struct utimbuf *times) { return -EROFS; }
static int deny_write(RO const char *path, RO const char *data, RO size_t size, RO off_t offset,
    RO struct fuse_file_info *fi) { return -EROFS; }
static int deny_setxattr(RO const char *path, RO const char *name, RO const char *value,
    RO size_t size, RO int flags, RO uint32_t position) { return -EROFS; }
static int deny_create(RO const char *path, RO mode_t mode, RO struct fuse_file_info *fi) { return -EROFS; }
static int deny_ftruncate(RO const char *path, RO off_t size, RO struct fuse_file_info *fi) { return -EROFS; }
static int deny_times(RO const char *path, RO const struct timespec *times) { return -EROFS; }
static int deny_write_buf(RO const char *path, RO struct fuse_bufvec *buffer, RO off_t offset,
    RO struct fuse_file_info *fi) { return -EROFS; }
static int deny_allocate(RO const char *path, RO int mode, RO off_t offset, RO off_t size,
    RO struct fuse_file_info *fi) { return -EROFS; }
static int deny_renamex(RO const char *first, RO const char *second, RO unsigned int flags) { return -EROFS; }
static int deny_exchange(RO const char *first, RO const char *second, RO unsigned long flags) { return -EROFS; }
static int deny_chflags(RO const char *path, RO uint32_t flags) { return -EROFS; }
static int deny_setattr(RO const char *path, RO struct setattr_x *attr) { return -EROFS; }
static int deny_fsetattr(RO const char *path, RO struct setattr_x *attr, RO struct fuse_file_info *fi) { return -EROFS; }
#undef RO

static const struct fuse_operations scenery_ops = {
    .getattr = scenery_getattr,
    .mknod = deny_mknod, .mkdir = deny_mode, .unlink = deny_path, .rmdir = deny_path,
    .symlink = deny_paths, .rename = deny_paths, .link = deny_paths, .chmod = deny_mode,
    .chown = deny_chown, .truncate = deny_truncate, .utime = deny_utime,
    .open = scenery_open, .read = scenery_read, .write = deny_write, .statfs = scenery_statfs,
    .flush = scenery_flush, .release = scenery_close, .fsync = scenery_sync,
    .setxattr = deny_setxattr, .getxattr = scenery_getxattr, .listxattr = scenery_listxattr, .removexattr = deny_paths,
    .opendir = scenery_opendir, .readdir = scenery_readdir, .releasedir = scenery_close, .fsyncdir = scenery_sync,
    .init = scenery_init, .destroy = scenery_destroy, .access = scenery_access, .create = deny_create,
    .ftruncate = deny_ftruncate, .fgetattr = scenery_fgetattr, .utimens = deny_times,
    .write_buf = deny_write_buf, .fallocate = deny_allocate, .renamex = deny_renamex, .setvolname = deny_path,
    .exchange = deny_exchange, .setbkuptime = deny_times, .setchgtime = deny_times, .setcrtime = deny_times,
    .chflags = deny_chflags, .setattr_x = deny_setattr, .fsetattr_x = deny_fsetattr,
};

static pthread_mutex_t startup_lock = PTHREAD_MUTEX_INITIALIZER;
static pthread_mutex_t transport_lock = PTHREAD_MUTEX_INITIALIZER;

#ifdef OSXP_FUSE_TEST
#define START_SECONDS 2
#define STOP_SECONDS 3
#define FORCE_SECONDS 1
extern int osxp_test_volume(const char *, struct statfs *);
extern int osxp_test_probe(const char *, struct statfs *);
extern int osxp_test_detach(const char *, bool);
#else
#define START_SECONDS 15
#define STOP_SECONDS 10
#define FORCE_SECONDS 2
#endif

static uint64_t monotonic_ns(void)
{
    return clock_gettime_nsec_np(CLOCK_MONOTONIC);
}

static uint64_t after_seconds(uint64_t seconds)
{
    return monotonic_ns() + seconds * 1000000000;
}

/* Only sleep under the condition, never during a filesystem or vendor call. */
static void wait_for_change(osxp_session *s, uint64_t deadline)
{
    uint64_t now = monotonic_ns();
    if (now >= deadline) return;
    uint64_t delay = deadline - now;
    if (delay > 50000000) delay = 50000000;
    struct timespec interval = {0, (long)delay};
    pthread_mutex_lock(&s->work.lock);
    pthread_cond_timedwait_relative_np(&s->work.changed, &s->work.lock, &interval);
    pthread_mutex_unlock(&s->work.lock);
}

#ifndef OSXP_FUSE_TEST
static const char *mount_alias(const char *path)
{
    // Darwin can report these system paths with or without their /private prefix.
    return strncmp(path, "/private/var/", 13) == 0 || strncmp(path, "/private/tmp/", 13) == 0 ||
        strncmp(path, "/private/etc/", 13) == 0 ? path + 8 : path;
}

static int mount_table(const char *path, struct statfs *result)
{
    int count = getfsstat(NULL, 0, MNT_NOWAIT);
    if (count < 0) return -errno;
    for (int attempt = 0; attempt < 5; ++attempt) {
        if (count > INT_MAX / (int)sizeof(struct statfs) - 16) return -EOVERFLOW;
        int capacity = count + 16;
        struct statfs *entries = calloc((size_t)capacity, sizeof(*entries));
        if (!entries) return -ENOMEM;
        count = getfsstat(entries, capacity * (int)sizeof(*entries), MNT_NOWAIT);
        int status = count < 0 ? -errno : 0;
        if (count >= 0 && count < capacity) {
            for (int i = 0; i < count; ++i) {
                if (strcmp(mount_alias(path), mount_alias(entries[i].f_mntonname)) != 0) continue;
                if (status == 1) { status = -EBUSY; break; }
                *result = entries[i];
                status = 1;
            }
        }
        free(entries);
        if (count < capacity) return status;
    }
    return -EAGAIN;
}
#else
#define mount_table osxp_test_volume
#endif

static bool same_volume(const struct statfs *a, const struct statfs *b)
{
    return memcmp(&a->f_fsid, &b->f_fsid, sizeof(a->f_fsid)) == 0 &&
        a->f_owner == b->f_owner && strcmp(a->f_fstypename, b->f_fstypename) == 0 &&
        strcmp(a->f_mntfromname, b->f_mntfromname) == 0 && strcmp(a->f_mntonname, b->f_mntonname) == 0;
}

static bool expected_volume(const osxp_session *s, const struct statfs *volume)
{
    if (volume->f_owner != geteuid() || !(volume->f_flags & MNT_RDONLY)) return false;
    if (selected.kind == MACFUSE) {
        return (strcmp(volume->f_fstypename, "macfuse") == 0 || strcmp(volume->f_fstypename, "osxfuse") == 0) &&
            strcmp(volume->f_mntfromname, s->label) == 0;
    }

    const char *source = volume->f_mntfromname;
    if (s->smb)
        return strcmp(volume->f_fstypename, "smbfs") == 0 &&
            (strstr(source, "@localhost/") || strstr(source, "@127.0.0.1/") ||
                strstr(source, "@[::1]/") || strncmp(source, "//localhost/", 12) == 0 ||
                strncmp(source, "//127.0.0.1/", 12) == 0);
    char fuse_t_source[48];
    snprintf(fuse_t_source, sizeof(fuse_t_source), "fuse-t:/%s", s->label);
    return strcmp(volume->f_fstypename, "nfs") == 0 &&
        (strcmp(source, fuse_t_source) == 0 ||
            strncmp(source, "localhost:", 10) == 0 || strncmp(source, "127.0.0.1:", 10) == 0 ||
            strncmp(source, "[::1]:", 6) == 0);
}

static bool same_node(const struct stat *a, const struct stat *b)
{
    return S_ISDIR(a->st_mode) && S_ISDIR(b->st_mode) && a->st_dev == b->st_dev &&
        a->st_ino == b->st_ino && a->st_uid == b->st_uid;
}

static int check_parent(const osxp_session *s)
{
    struct stat current;
    if (lstat(s->parent, &current) != 0) return -errno;
    return same_node(&s->parent_identity, &current) ? 0 : -ESTALE;
}

static int directory_empty(const osxp_session *s)
{
    int fd = openat(s->parent_fd, s->leaf, O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC);
    if (fd < 0) return -errno;
    struct stat current;
    if (fstat(fd, &current) != 0 || !same_node(&s->directory_identity, &current)) {
        close(fd);
        return -ESTALE;
    }
    DIR *dir = fdopendir(fd);
    if (!dir) {
        int error = errno;
        close(fd);
        return -error;
    }
    int status = 0;
    errno = 0;
    struct dirent *item;
    while ((item = readdir(dir)) != NULL) {
        if (strcmp(item->d_name, ".") && strcmp(item->d_name, "..")) {
            status = -ENOTEMPTY;
            break;
        }
    }
    if (errno && status == 0) status = -errno;
    closedir(dir);
    return status;
}

static int reject_mount(const char *path)
{
    struct statfs entry;
    int exists = mount_table(path, &entry);
    return exists == 1 ? -EBUSY : exists;
}

static int acquire_directory(osxp_session *s, const char *path)
{
    if (strlen(path) >= PATH_MAX || path[0] != '/') return -EINVAL;
    char parent[PATH_MAX];
    memcpy(parent, path, strlen(path) + 1);
    char *slash = strrchr(parent, '/');
    size_t length = strlen(slash + 1);
    if (!length || length >= sizeof(s->leaf) || !strcmp(slash + 1, ".") || !strcmp(slash + 1, "..")) return -EINVAL;
    memcpy(s->leaf, slash + 1, length + 1);
    if (slash == parent) ++slash;
    *slash = 0;
    if (!realpath(parent, s->parent)) return -errno;
    int n = snprintf(s->path, sizeof(s->path), "%s%s%s", s->parent, strcmp(s->parent, "/") ? "/" : "", s->leaf);
    if (n < 0 || (size_t)n >= sizeof(s->path)) return -ENAMETOOLONG;
    int result = reject_mount(s->path);
    if (result) return result;
    s->parent_fd = open(s->parent, O_RDONLY | O_DIRECTORY | O_CLOEXEC | O_NOFOLLOW);
    if (s->parent_fd < 0) return -errno;
    if (fstat(s->parent_fd, &s->parent_identity) != 0) return -errno;
    if ((result = check_parent(s))) return result;
    struct stat node;
    if (fstatat(s->parent_fd, s->leaf, &node, AT_SYMLINK_NOFOLLOW) == 0) return -EEXIST;
    if (errno != ENOENT) return -errno;
    if (mkdirat(s->parent_fd, s->leaf, 0700) != 0) return -errno;
    if (fstatat(s->parent_fd, s->leaf, &s->directory_identity, AT_SYMLINK_NOFOLLOW) != 0) return -errno;
    if (!S_ISDIR(s->directory_identity.st_mode) || s->directory_identity.st_uid != geteuid()) return -ESTALE;
    s->owned = true;
    return 0;
}

static int check_directory(const osxp_session *s)
{
    int result = reject_mount(s->path);
    if (result || (result = check_parent(s))) return result;
    return directory_empty(s);
}

static int remove_directory(const osxp_session *s)
{
    if (!s->owned) return 0;
    int result = reject_mount(s->path);
    if (result || (result = check_parent(s))) return result;
    struct stat leaf;
    if (fstatat(s->parent_fd, s->leaf, &leaf, AT_SYMLINK_NOFOLLOW) != 0) return errno == ENOENT ? 0 : -errno;
    if (!same_node(&s->directory_identity, &leaf)) return -ESTALE;
    // unlinkat itself enforces emptiness, even if a file appears just before removal.
    if (unlinkat(s->parent_fd, s->leaf, AT_REMOVEDIR) != 0 && errno != ENOENT) return -errno;
    if (fstatat(s->parent_fd, s->leaf, &leaf, AT_SYMLINK_NOFOLLOW) == 0) return -ESTALE;
    return errno == ENOENT ? 0 : -errno;
}

static void job_finished(osxp_session *s, worker *job, int status)
{
    pthread_mutex_lock(&s->work.lock);
    job->status = status;
    job->done = true;
    pthread_cond_broadcast(&s->work.changed);
    pthread_mutex_unlock(&s->work.lock);
}

static int launch_job(osxp_session *s, worker *job, void *(*run)(void *))
{
    if (job->started) return 0;
    job->done = false;
    int error = pthread_create(&job->thread, NULL, run, s);
    if (error) return -error;
    job->started = true;
    return 0;
}

static bool join_if_done(osxp_session *s, worker *job)
{
    if (!job->started) return true;
    pthread_mutex_lock(&s->work.lock);
    bool done = job->done;
    pthread_mutex_unlock(&s->work.lock);
    if (done) {
        pthread_join(job->thread, NULL);
        job->started = false;
    }
    return done;
}

static void *run_loop(void *opaque)
{
    osxp_session *s = opaque;
    int status = selected.loop(s->fuse);
    pthread_mutex_lock(&s->work.lock);
    s->loop_ended = true;
    pthread_cond_broadcast(&s->work.changed);
    pthread_mutex_unlock(&s->work.lock);
    s->work.callbacks.ended(s->work.ctx, status);
    job_finished(s, &s->loop, status);
    return NULL;
}

static void *run_probe(void *opaque)
{
    osxp_session *s = opaque;
    struct statfs volume;
#ifdef OSXP_FUSE_TEST
    int result = osxp_test_probe(s->path, &volume);
#else
    int fd = open(s->path, O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC);
    int result = fd < 0 ? -errno : 0;
    if (fd >= 0) {
        if (fstatfs(fd, &volume) != 0) result = -errno;
        close(fd);
    }
#endif
    if (!result && !same_volume(&s->volume, &volume)) result = -ESTALE;
    job_finished(s, &s->probe, result);
    return NULL;
}

static int mount_transport(osxp_session *s)
{
    char *profile = selected.kind == MACFUSE
        ? "ro,direct_io,nolocalcaches,nobrowse,noappledouble,noapplexattr,fsname=%s,volname=%s,entry_timeout=0,attr_timeout=0,negative_timeout=0"
        : s->smb ? "backend=smb,ro,noattrcache,nonamedattr,nobrowse,volname=%s"
        : "backend=nfs,ro,noattrcache,nonamedattr,nobrowse,volname=%s";
    char options[256], program[] = "orthostreamxp", option[] = "-o";
    int length = snprintf(options, sizeof(options), profile, s->label, s->label);
    if (length < 0 || (size_t)length >= sizeof(options)) return -EOVERFLOW;
    char *argv[] = {program, option, options, NULL};
    struct fuse_args args = FUSE_ARGS_INIT(3, argv);
    s->transport_stage = "fuse_mount";
    errno = 0;
    s->channel = selected.mount(s->path, &args);
    int error = errno;
    if (s->channel) {
        s->transport_stage = "fuse_new";
        errno = 0;
        s->fuse = selected.create(s->channel, &args, &scenery_ops, sizeof(scenery_ops), s);
        error = errno;
    }
    selected.free_args(&args);
    return s->fuse ? 0 : -(error ? error : EIO);
}

static void *start_transport(void *opaque)
{
    osxp_session *s = opaque;
    pthread_mutex_lock(&transport_lock);
    pthread_mutex_lock(&s->work.lock);
    bool stopped = s->work.stopping;
    pthread_mutex_unlock(&s->work.lock);
    int status = stopped ? -ECANCELED : check_directory(s);
    if (!status) status = mount_transport(s);
    pthread_mutex_unlock(&transport_lock);
    job_finished(s, &s->start, status);
    return NULL;
}

static int wait_ready(osxp_session *s, uint64_t deadline)
{
    while (monotonic_ns() < deadline) {
        pthread_mutex_lock(&s->work.lock);
        bool ended = s->loop_ended;
        bool init = s->work.initialized;
        pthread_mutex_unlock(&s->work.lock);
        if (ended) return -EIO;

        struct statfs observed;
        int present = mount_table(s->path, &observed);
        if (present < 0) return present;
        if (present == 1 && (!expected_volume(s, &observed) || (s->volume_observed && !same_volume(&s->volume, &observed))))
            return -EBUSY;
        if (present == 1 && !s->volume_observed) {
            s->volume = observed;
            s->volume_observed = true;
        }
        if (init && present == 1 && join_if_done(s, &s->probe)) {
            if (s->probe.done && (s->probe.status == -EACCES || s->probe.status == -EPERM))
                return s->probe.status;
            if (s->probe.done && s->probe.status == 0) {
                pthread_mutex_lock(&s->work.lock);
                ended = s->loop_ended;
                pthread_mutex_unlock(&s->work.lock);
                return ended ? -EIO : 0;
            }
            int result = launch_job(s, &s->probe, run_probe);
            if (result) return result;
        }
        wait_for_change(s, deadline);
    }
    if (join_if_done(s, &s->probe) && (s->probe.status == -EACCES || s->probe.status == -EPERM))
        return s->probe.status;
    return -ETIMEDOUT;
}

static int owned_volume(osxp_session *s)
{
    struct statfs current;
    int present = mount_table(s->path, &current);
    if (present != 1) return present;
    if (!s->volume_observed) {
        if (!s->channel || !expected_volume(s, &current)) return -EBUSY;
        s->volume = current;
        s->volume_observed = true;
    }
    return same_volume(&s->volume, &current) ? 1 : -EBUSY;
}

static int detach_volume(osxp_session *s, bool force)
{
    struct statfs current;
    int present = mount_table(s->path, &current);
    if (present != 1) return present;
    if (!same_volume(&s->volume, &current)) return -EBUSY;
#ifdef OSXP_FUSE_TEST
    return osxp_test_detach(s->path, force);
#else
    if (!force) return unmount(s->path, 0) == 0 ? 0 : -errno;
    if (unmount(s->path, MNT_FORCE) == 0) return 0;
    char *argv[] = {"/usr/sbin/diskutil", "unmount", "force", s->path, NULL};
    pid_t child;
    extern char **environ;
    int error = posix_spawn(&child, argv[0], NULL, NULL, argv, environ);
    if (error) return -error;
    int status;
    while (waitpid(child, &status, 0) < 0) if (errno != EINTR) return -errno;
    return WIFEXITED(status) && WEXITSTATUS(status) == 0 ? 0 : -EBUSY;
#endif
}

static void *normal_detach(void *opaque)
{
    osxp_session *s = opaque;
    job_finished(s, &s->normal, detach_volume(s, false));
    return NULL;
}

static void *forced_detach(void *opaque)
{
    osxp_session *s = opaque;
    job_finished(s, &s->forced, detach_volume(s, true));
    return NULL;
}

static void *vendor_unmount(void *opaque)
{
    osxp_session *s = opaque;
    if (selected.kind == FUSE_T) {
        // The FUSE-T helper closes transport descriptors but leaves the channel allocation attached.
        selected.unmount(NULL, s->channel);
        if (!s->fuse && selected.destroy_channel) selected.destroy_channel(s->channel);
    } else if (!s->fuse) {
        // An unattached macFUSE channel is consumed by the helper when it has no disk.
        selected.unmount(s->path, s->channel);
    }
    // Once the verified macFUSE volume is detached, fuse_destroy releases its attached channel.
    // Calling its helper without a disk would dispose the same channel twice.
    job_finished(s, &s->vendor, 0);
    return NULL;
}

static int stop(osxp_session *s)
{
    pthread_mutex_lock(&s->work.lock);
    s->work.stopping = true;
    pthread_cond_broadcast(&s->work.changed);
    pthread_mutex_unlock(&s->work.lock);
    uint64_t deadline = after_seconds(STOP_SECONDS);
    while (!join_if_done(s, &s->start)) {
        if (monotonic_ns() >= deadline) return -ETIMEDOUT;
        wait_for_change(s, deadline);
    }
    if (s->fuse && s->loop.started && !s->exit_requested) {
        s->exit_requested = true;
        selected.exit(s->fuse);
    }
    uint64_t force_at = after_seconds(FORCE_SECONDS);
    while (monotonic_ns() < deadline) {
        int present = s->owned ? owned_volume(s) : 0;
        bool loop_done = join_if_done(s, &s->loop);
        bool probe_done = join_if_done(s, &s->probe);
        bool normal_done = join_if_done(s, &s->normal);
        bool forced_done = join_if_done(s, &s->forced);
        bool vendor_done = join_if_done(s, &s->vendor);
        bool grace_expired = monotonic_ns() >= force_at;
        int result;
        if (present == 1 && normal_done && !s->normal.done) {
            if ((result = launch_job(s, &s->normal, normal_detach))) return result;
            normal_done = false;
        }
        if (present == 1 && grace_expired && forced_done && !s->forced.done) {
            if ((result = launch_job(s, &s->forced, forced_detach))) return result;
            forced_done = false;
        }
        // FUSE-T's monitor command wakes its socket workers even after the OS has detached the network volume.
        // macFUSE's helper may destroy a channel, so it is never invoked against an active loop.
        if (s->channel && vendor_done && !s->vendor.done &&
            ((selected.kind == FUSE_T && (present == 0 || (present == 1 && grace_expired) || loop_done)) ||
                (selected.kind == MACFUSE && loop_done && present == 0))) {
            if ((result = launch_job(s, &s->vendor, vendor_unmount))) return result;
            vendor_done = false;
        }
        if (loop_done && probe_done && normal_done && forced_done && vendor_done &&
            (!s->channel || s->vendor.done) && present <= 0) {
            if (s->fuse) selected.destroy(s->fuse);
            s->fuse = NULL;
            s->channel = NULL;
            return present < 0 ? present : remove_directory(s);
        }
        wait_for_change(s, deadline);
    }
    if (!s->normal.started) s->normal.done = false;
    if (!s->forced.started) s->forced.done = false;
    return -ETIMEDOUT;
}

static void free_session(osxp_session *s)
{
    if (s->parent_fd >= 0) close(s->parent_fd);
    pthread_cond_destroy(&s->work.changed);
    pthread_mutex_destroy(&s->work.lock);
    free(s);
}

static bool valid_label(const char *label)
{
    if (!label) return false;
    size_t length = strlen(label);
    if (!length || length >= 32) return false;
    for (const unsigned char *c = (const unsigned char *)label; *c; ++c)
        if (!((*c >= 'a' && *c <= 'z') || (*c >= 'A' && *c <= 'Z') || (*c >= '0' && *c <= '9'))) return false;
    return true;
}

int32_t osxp_fuse_mount(const char *mountpoint, const char *label, uint32_t threads,
    const osxp_callbacks *callbacks, void *ctx, osxp_session **out, char *error, uint32_t cap)
{
    if (out) *out = NULL;
    if (error && cap) *error = 0;
    if (!out || !ctx || !mountpoint || mountpoint[0] != '/' || !valid_label(label) ||
        threads < 2 || threads > 512 || !callbacks || callbacks->abi != 1 || callbacks->bytes != sizeof(*callbacks) ||
        !callbacks->stat || !callbacks->open || !callbacks->read || !callbacks->list || !callbacks->close || !callbacks->ended) {
        if (error && cap) snprintf(error, cap, "mount arguments: %s", strerror(EINVAL));
        return -EINVAL;
    }
    if (!osxp_fuse_detect(error, cap)) return -ENODEV;

    osxp_session *s = calloc(1, sizeof(*s));
    if (!s) return -ENOMEM;
    s->parent_fd = -1;
    int status = pthread_mutex_init(&s->work.lock, NULL);
    if (status) { free(s); return -status; }
    status = pthread_cond_init(&s->work.changed, NULL);
    if (status) { pthread_mutex_destroy(&s->work.lock); free(s); return -status; }
    s->work.callbacks = *callbacks;
    s->work.ctx = ctx;
    s->work.permits = threads;
    memcpy(s->label, label, strlen(label) + 1);
#if defined(OSXP_FUSE_TEST)
    s->smb = selected.kind == FUSE_T && getenv("OSXP_TEST_SMB") != NULL;
#elif OSXP_FUSE_QUALIFICATION_SMB
    s->smb = selected.kind == FUSE_T;
#endif

    pthread_mutex_lock(&startup_lock);
    s->stage = "mountpoint preflight";
    status = acquire_directory(s, mountpoint);
    uint64_t deadline = after_seconds(START_SECONDS);
    if (!status) {
        s->stage = "opening the libfuse transport";
        status = launch_job(s, &s->start, start_transport);
        while (!status && !join_if_done(s, &s->start)) {
            if (monotonic_ns() >= deadline) status = -ETIMEDOUT;
            else wait_for_change(s, deadline);
        }
        if (!status) {
            status = s->start.status;
            if (s->transport_stage) s->stage = s->transport_stage;
        }
    }
    if (!status) {
        s->stage = "starting the libfuse loop";
        status = launch_job(s, &s->loop, run_loop);
    }
    if (!status) {
        s->stage = "waiting for the initialized volume and root probe";
        status = wait_ready(s, deadline);
    }
    if (status) {
        int cleanup = stop(s);
        if (error && cap) {
            snprintf(error, cap, "%s using %s (%s) at '%s': %s (errno %d)%s%s",
                s->stage, backend_name(selected.kind), selected.path, mountpoint, strerror(-status), -status,
                cleanup ? "; waiting for cleanup: " : "", cleanup ? strerror(-cleanup) : "");
        }
        if (!cleanup) free_session(s);
        else *out = s;
    } else {
        if (error && cap) *error = 0;
        *out = s;
    }
    pthread_mutex_unlock(&startup_lock);
    return status;
}

int32_t osxp_fuse_unmount(osxp_session *s)
{
    if (!s) return 0;
    int result = stop(s);
    if (!result) free_session(s);
    return result;
}
