/* Command-line bridge to the USB storage areas exposed by Switch Manager. */
#include <libmtp.h>
#include <stdio.h>
#include <stdint.h>
#include <inttypes.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>

static void stop(const char *msg) { fprintf(stderr, "%s\n", msg); exit(1); }
static int safe(const char *s) {
    return s && *s && strcmp(s, ".") && strcmp(s, "..") && !strpbrk(s, "\t\r\n/\\");
}
static LIBMTP_file_t *lookup(LIBMTP_mtpdevice_t *d,uint32_t storage,uint32_t parent,const char *name) {
    LIBMTP_file_t *items=LIBMTP_Get_Files_And_Folders(d,storage,parent);
    for (LIBMTP_file_t *f=items;f;f=f->next)
        if(f->filename && !strcmp(f->filename,name))return f;
    stop("An item on the Switch could not be found.");return NULL;
}
static int sent(const uint64_t bytes, const uint64_t total, const void *context) {
    (void)total;
    (void)context;
    printf("%" PRIu64 "\n", bytes);
    fflush(stdout);
    return 0;
}
int main(int argc,char **argv) {
    if(argc==2 && !strcmp(argv[1],"--self-test")) { LIBMTP_Init(); return LIBMTP_Get_Filetype_Description(LIBMTP_FILETYPE_FOLDER) ? 0 : 1; }
    if(argc<4)return 2;
    LIBMTP_Init();LIBMTP_raw_device_t *raw=NULL;int count=0;
    if(LIBMTP_Detect_Raw_Devices(&raw,&count)!=LIBMTP_ERROR_NONE || count!=1)
        stop("Connect one Switch and open PC transfer → USB cable. Close other MTP applications.");
    LIBMTP_mtpdevice_t *d=LIBMTP_Open_Raw_Device_Uncached(raw);free(raw);
    if(!d || LIBMTP_Get_Storage(d,LIBMTP_STORAGE_SORTBY_NOTSORTED)!=0)stop("Could not open Switch storage.");
    uint32_t storage=0;int nexus=0;
    for(LIBMTP_devicestorage_t *s=d->storage;s;s=s->next) {
        const char *name=s->StorageDescription;
        if(!name)continue;
        if(!strcmp(name,"Nexus Library"))nexus=1;
        if(!strcmp(name,argv[2])){if(storage)stop("Duplicate storage name.");storage=s->id;}
    }
    if(!nexus || !storage)stop("Choose the USB cable screen in Nexus Manager on your Switch.");
    uint32_t parent=LIBMTP_FILES_AND_FOLDERS_ROOT;char *path=argv[3],*part;
    while((part=strchr(path,'/'))!=NULL){
        *part='\0';if(!safe(path))return 2;LIBMTP_file_t *f=lookup(d,storage,parent,path);
        if(f->filetype!=LIBMTP_FILETYPE_FOLDER)return 2;parent=f->item_id;path=part+1;
    }
    if(*path && !safe(path))return 2;
    if(!strcmp(argv[1],"list")){
        if(*path)parent=lookup(d,storage,parent,path)->item_id;
        LIBMTP_file_t *items=LIBMTP_Get_Files_And_Folders(d,storage,parent);
        for(LIBMTP_file_t *f=items;f;f=f->next)if(safe(f->filename))printf("%c\t%" PRIu64 "\t%s\n",f->filetype==LIBMTP_FILETYPE_FOLDER?'D':'F',f->filesize,f->filename);
    }else if(argc==5 && *path){
        if(!strcmp(argv[1],"get")){
            LIBMTP_file_t *f=lookup(d,storage,parent,path);
            if(f->filesize>8*1024*1024 || LIBMTP_Get_File_To_File(d,f->item_id,argv[4],NULL,NULL))stop("Failed to read the library snapshot.");
        }else if(!strcmp(argv[1],"mkdir")){
            if(!LIBMTP_Create_Folder(d,path,parent==LIBMTP_FILES_AND_FOLDERS_ROOT?0:parent,storage))stop("Could not create the NRO folder.");
        }else if(!strcmp(argv[1],"put")){
            struct stat st;if(stat(argv[4],&st) || !S_ISREG(st.st_mode))return 2;
            LIBMTP_file_t *f=LIBMTP_new_file_t();if(!f)return 1;
            f->storage_id=storage;f->parent_id=parent==LIBMTP_FILES_AND_FOLDERS_ROOT?0:parent;f->filename=strdup(path);f->filesize=st.st_size;f->filetype=LIBMTP_FILETYPE_UNKNOWN;
            if(LIBMTP_Send_File_From_File(d,argv[4],f,sent,NULL))stop("Switch did not accept this transfer.");
            LIBMTP_destroy_file_t(f);
        }else return 2;
    }else return 2;
    LIBMTP_Release_Device(d);return 0;
}
