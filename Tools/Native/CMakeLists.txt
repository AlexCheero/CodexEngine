# The native libraries of BRUTAL's bindings that no package has for phones: the Vulkan Memory Allocator (vma), stb's picture reader and writer
# (stb) and Jolt (jolt), built from their authors' own sources. Docs/Export.md, "Native libraries for phones".
#
#   cmake -S Tools/Native -B build/android -DVMA_HEADERS=<folder> -DSTB_HEADERS=<folder> -DVULKAN_HEADERS=<folder> -DJOLT=<folder> \
#         -DCMAKE_TOOLCHAIN_FILE=$ANDROID_NDK/build/cmake/android.toolchain.cmake -DANDROID_ABI=arm64-v8a -DANDROID_PLATFORM=android-33
#   cmake -S Tools/Native -B build/ios ... -DCMAKE_SYSTEM_NAME=iOS -DCMAKE_OSX_ARCHITECTURES=arm64 -DCMAKE_OSX_DEPLOYMENT_TARGET=16.0      (on a Mac)
#   cmake --build build/android --config Release        and    cmake --install build/android --prefix <the game's folder "Natives">
cmake_minimum_required(VERSION 3.27)
project(CodexNative C CXX)

if(NOT CMAKE_BUILD_TYPE AND NOT CMAKE_CONFIGURATION_TYPES)
  set(CMAKE_BUILD_TYPE Release)
endif()

set(VMA_HEADERS "" CACHE PATH "The folder with vk_mem_alloc.h: VulkanMemoryAllocator/include")
set(VULKAN_HEADERS "" CACHE PATH "The folder with vulkan/vulkan.h: Vulkan-Headers/include. Android's NDK has its own")
set(STB_HEADERS "" CACHE PATH "The folder with stb_image.h and stb_image_write.h")

find_file(VMA_HEADER vk_mem_alloc.h HINTS "${VMA_HEADERS}" NO_CMAKE_FIND_ROOT_PATH)
find_file(STB_HEADER stb_image.h HINTS "${STB_HEADERS}" PATH_SUFFIXES stb NO_CMAKE_FIND_ROOT_PATH)
foreach(header VMA_HEADER STB_HEADER)
  if(NOT ${header})
    message(FATAL_ERROR "${header} is not found: name its folder with -D${header}S=<folder>")
  endif()
endforeach()
get_filename_component(VMA_FOLDER "${VMA_HEADER}" DIRECTORY)
get_filename_component(STB_FOLDER "${STB_HEADER}" DIRECTORY)

# An iOS app has them inside its program; Android loads them as files.
if(CMAKE_SYSTEM_NAME STREQUAL "iOS")
  set(KIND STATIC)
else()
  set(KIND SHARED)
endif()

add_library(vma ${KIND} vma.cpp)
target_include_directories(vma PRIVATE "${VMA_FOLDER}")
if(VULKAN_HEADERS)
  target_include_directories(vma BEFORE PRIVATE "${VULKAN_HEADERS}")
endif()
target_compile_features(vma PRIVATE cxx_std_17)

add_library(stb ${KIND} stb.c)
target_include_directories(stb PRIVATE "${STB_FOLDER}")

# Jolt, whole, with the functions of jolt.cpp around it.
set(LIBRARIES vma stb)
set(JOLT "" CACHE PATH "The folder of Jolt's sources, github.com/jrouwe/JoltPhysics at v5.6.0. Without it jolt is not built")
if(JOLT)
  set(OVERRIDE_CXX_FLAGS OFF CACHE BOOL "")
  set(GENERATE_DEBUG_SYMBOLS OFF CACHE BOOL "")
  set(ENABLE_ALL_WARNINGS OFF CACHE BOOL "")
  set(ENABLE_INSTALL OFF CACHE BOOL "")
  set(INTERPROCEDURAL_OPTIMIZATION OFF CACHE BOOL "")
  set(FLOATING_POINT_EXCEPTIONS_ENABLED OFF CACHE BOOL "")
  set(DEBUG_RENDERER_IN_DEBUG_AND_RELEASE OFF CACHE BOOL "")
  set(PROFILER_IN_DEBUG_AND_RELEASE OFF CACHE BOOL "")
  set(CPP_RTTI_ENABLED ON CACHE BOOL "")
  foreach(unused JPH_USE_DX12 JPH_USE_VK JPH_USE_MTL JPH_USE_CPU_COMPUTE USE_AVX USE_AVX2 USE_LZCNT USE_TZCNT USE_F16C USE_FMADD)
    set(${unused} OFF CACHE BOOL "")
  endforeach()
  set(JPH_BUILD_SHARED_LIBS OFF CACHE BOOL "")
  set(CMAKE_POSITION_INDEPENDENT_CODE ON)
  add_subdirectory("${JOLT}/Build" jolt-sources EXCLUDE_FROM_ALL)
  add_library(jolt ${KIND} jolt.cpp $<TARGET_OBJECTS:Jolt>)
  target_link_libraries(jolt PRIVATE $<COMPILE_ONLY:Jolt>)
  target_include_directories(jolt PRIVATE "${JOLT}")
  target_compile_features(jolt PRIVATE cxx_std_17)
  if(KIND STREQUAL "SHARED" AND NOT ANDROID)
    find_package(Threads REQUIRED)
    target_link_libraries(jolt PRIVATE Threads::Threads)
  endif()
  list(APPEND LIBRARIES jolt)
endif()

foreach(library IN LISTS LIBRARIES)
  set_target_properties(${library} PROPERTIES POSITION_INDEPENDENT_CODE ON C_VISIBILITY_PRESET hidden CXX_VISIBILITY_PRESET hidden)
  if(KIND STREQUAL "SHARED" AND NOT APPLE)
    # Phones with pages of 16 kB, which Google Play asks for, load no library laid out for less.
    target_link_options(${library} PRIVATE -Wl,-z,max-page-size=16384 -Wl,--no-undefined)
    if(ANDROID)
      target_link_options(${library} PRIVATE -static-libstdc++ -Wl,-S)
    endif()
  endif()
  # An older header lacks functions the bindings know. The engine does without them unless a game calls one.
  add_custom_command(TARGET ${library} POST_BUILD
    COMMAND ${CMAKE_COMMAND} -DNM=${CMAKE_NM} -DLIBRARY=$<TARGET_FILE:${library}> -DFUNCTIONS=${CMAKE_CURRENT_SOURCE_DIR}/${library}.functions.txt -P ${CMAKE_CURRENT_SOURCE_DIR}/CheckFunctions.cmake
    VERBATIM)
endforeach()
target_link_libraries(stb PRIVATE $<$<NOT:$<BOOL:${APPLE}>>:m>)

install(TARGETS ${LIBRARIES} LIBRARY DESTINATION . ARCHIVE DESTINATION .)
