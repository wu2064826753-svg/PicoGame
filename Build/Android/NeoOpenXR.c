#include <dlfcn.h>
#include <android/log.h>
#include <stdint.h>
typedef int32_t (*entry)(const void*,void*);
static void *lib;
static int32_t forward(const char *name,const void *a,void *b){
 if(!lib)lib=dlopen("libopenxr_forwardloader.so",RTLD_NOW|RTLD_LOCAL);
 entry fn=lib?(entry)dlsym(lib,name):0;
 if(!fn){__android_log_print(6,"NeoXR","%s: %s",name,dlerror());return -2;}
 int32_t result=b?fn(a,b):((int32_t (*)(const void*))fn)(a);
 __android_log_print(4,"NeoXR","%s: %d",name,result);return result;
}
int32_t xrInitializeLoaderKHR(const void *a){return forward("xrInitializeLoaderKHR",a,0);}

#include <openxr/openxr.h>
#include <string.h>
#include <stdlib.h>
// OpenXR loader negotiation ABI v1 on Android arm64.
typedef struct {
 uint32_t type, version;
 size_t size;
 uint32_t interfaceVersion;
 XrVersion apiVersion;
 PFN_xrGetInstanceProcAddr get;
} RuntimeRequest;
static PFN_xrGetInstanceProcAddr original;
static XrResult suggest(XrInstance inst,const XrInteractionProfileSuggestedBinding *info){
 PFN_xrSuggestInteractionProfileBindings submit=NULL;
 PFN_xrPathToString path=NULL;
 XrResult r=original(inst,"xrSuggestInteractionProfileBindings",(PFN_xrVoidFunction*)&submit);
 if(XR_FAILED(r))return r;
 r=submit(inst,info);
 if(r!=XR_ERROR_PATH_UNSUPPORTED || XR_FAILED(original(inst,"xrPathToString",(PFN_xrVoidFunction*)&path)))return r;
 XrInteractionProfileSuggestedBinding retry=*info;
 XrActionSuggestedBinding *list=calloc(info->countSuggestedBindings,sizeof(*list));
 if(!list)return r;
 uint32_t n=0,len;
 char buf[XR_MAX_PATH_LENGTH];
 for(uint32_t i=0;i<info->countSuggestedBindings;i++){
  XrActionSuggestedBinding item=info->suggestedBindings[i];
  if(XR_SUCCEEDED(path(inst,item.binding,sizeof(buf),&len,buf)) &&
    (!strcmp(buf,"/user/hand/left/input/grip_surface/pose") ||
     !strcmp(buf,"/user/hand/right/input/grip_surface/pose")))continue;
  list[n++]=item;
 }
 if(n && n<info->countSuggestedBindings){
  retry.countSuggestedBindings=n;
  retry.suggestedBindings=list;
  r=submit(inst,&retry);
  if(XR_SUCCEEDED(path(inst,info->interactionProfile,sizeof(buf),&len,buf)))
   __android_log_print(4,"NeoXR","%s retained %u result %d",buf,n,r);
 }
 free(list);
 return r;
}
// Log the native recommendations without changing them.
static XrResult views(XrInstance inst,XrSystemId system,XrViewConfigurationType type,
 uint32_t capacity,uint32_t *count,XrViewConfigurationView *out){
 PFN_xrEnumerateViewConfigurationViews query=NULL;
 XrResult r=original(inst,"xrEnumerateViewConfigurationViews",(PFN_xrVoidFunction*)&query);
 if(XR_FAILED(r))return r;
 r=query(inst,system,type,capacity,count,out);
 if(r==XR_SUCCESS && out && count && capacity>=*count && type==XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO){
  for(uint32_t i=0;i<*count;i++){
   XrViewConfigurationView *v=&out[i];
   __android_log_print(4,"NeoXR","eye %ux%u",v->recommendedImageRectWidth,v->recommendedImageRectHeight);
  }
 }
 return r;
}
static XrResult lookup(XrInstance inst,const char *name,PFN_xrVoidFunction *fn){
 XrResult r=original(inst,name,fn);
 if(XR_SUCCEEDED(r) && !strcmp(name,"xrEnumerateViewConfigurationViews"))*fn=(PFN_xrVoidFunction)views;
 if(XR_SUCCEEDED(r) && !strcmp(name,"xrSuggestInteractionProfileBindings"))*fn=(PFN_xrVoidFunction)suggest;
 return r;
}
int32_t xrNegotiateLoaderRuntimeInterface(const void *a,RuntimeRequest *b){
 int32_t r=forward("xrNegotiateLoaderRuntimeInterface",a,b);
 if(!r && b && b->size>=sizeof(*b) && b->get && b->get!=lookup){
  original=b->get;
  b->get=lookup;
 }
 return r;
}

