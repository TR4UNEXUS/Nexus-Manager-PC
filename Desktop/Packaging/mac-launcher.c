#include <mach-o/dyld.h>
#include <limits.h>
#include <libgen.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

int main(int argc, char **argv) {
    (void)argc;
    char binary[PATH_MAX], resolved[PATH_MAX], runtime[PATH_MAX];
    uint32_t size=sizeof(binary);
    if (_NSGetExecutablePath(binary,&size)!=0 || !realpath(binary,resolved)) return 1;
    int count=snprintf(runtime,sizeof(runtime),"%s/../Resources/runtime/NexusManager",dirname(resolved));
    if (count<0 || (size_t)count>=sizeof(runtime)) return 1;
    argv[0]=runtime;
    execv(runtime,argv);
    perror("Could not start Nexus Manager");
    return 1;
}
