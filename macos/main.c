// Keep the running executable in Contents/MacOS for Finder, Dock and the
// updater. Load the matching self-contained runtime directly from this app.
#include <dlfcn.h>
#include <limits.h>
#include <mach-o/dyld.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#if defined(__arm64__)
#define SLICE "arm64"
#elif defined(__x86_64__)
#define SLICE "x86_64"
#else
#error Unsupported processor
#endif

// .NET 8 hostfxr.h, hostfxr_main_startupinfo_fn (framework-independent apphost).
typedef int32_t (*start_fn)(int, const char **, const char *, const char *, const char *);

int main(int argc, const char **argv)
{
    char raw[PATH_MAX], executable[PATH_MAX], root[PATH_MAX], fxr[PATH_MAX], assembly[PATH_MAX];
    uint32_t size = sizeof(raw);
    if (_NSGetExecutablePath(raw, &size) != 0 || !realpath(raw, executable))
        return 1;
    char *slash = strrchr(executable, '/');
    if (!slash || snprintf(raw, sizeof(raw), "%.*s/../Resources/Runtime/" SLICE,
                          (int)(slash - executable), executable) >= (int)sizeof(raw) ||
        !realpath(raw, root) ||
        snprintf(fxr, sizeof(fxr), "%s/libhostfxr.dylib", root) >= (int)sizeof(fxr) ||
        snprintf(assembly, sizeof(assembly), "%s/HaloReloaded.dll", root) >= (int)sizeof(assembly))
        return 1;
    void *library = dlopen(fxr, RTLD_NOW | RTLD_LOCAL);
    start_fn start = library ? (start_fn)dlsym(library, "hostfxr_main_startupinfo") : NULL;
    if (!start) {
        fprintf(stderr, "Could not load the bundled .NET runtime: %s\n", dlerror());
        return 1;
    }
    return start(argc, argv, executable, root, assembly);
}
