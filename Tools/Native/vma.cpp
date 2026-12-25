// The Vulkan Memory Allocator as Brutal.Vulkan.Vma calls it. The bindings hand over vkGetInstanceProcAddr and vkGetDeviceProcAddr, and their
// VmaVulkanFunctions is that of Vulkan 1.3.
#define VMA_STATIC_VULKAN_FUNCTIONS 0
#define VMA_DYNAMIC_VULKAN_FUNCTIONS 1
#define VMA_VULKAN_VERSION 1003000
#define VMA_CALL_PRE __attribute__((visibility("default")))
#define VMA_IMPLEMENTATION
// (the header's own mutexes and logs, and its unused parts, are no matter for warnings of ours)
#if defined(__GNUC__)
#pragma GCC diagnostic ignored "-Wunused-variable"
#pragma GCC diagnostic ignored "-Wunused-parameter"
#endif
#if defined(__clang__)
#pragma clang diagnostic ignored "-Wnullability-completeness"
#endif
#include "vk_mem_alloc.h"
