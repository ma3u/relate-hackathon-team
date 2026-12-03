cmake_minimum_required(VERSION 3.22.1)
project(klarbefund_jni C)

set(RELATE_JNI_LIB "${CMAKE_CURRENT_SOURCE_DIR}/../jniLibs/${ANDROID_ABI}/librelate_ffi.so")
if(NOT EXISTS "${RELATE_JNI_LIB}")
    message(FATAL_ERROR "Missing ${RELATE_JNI_LIB}. Run python apps/android/scripts/build_relate_android.py first.")
endif()

add_library(relate_ffi SHARED IMPORTED)
set_target_properties(relate_ffi PROPERTIES IMPORTED_LOCATION "${RELATE_JNI_LIB}")

add_library(klarbefund_jni SHARED
    klarbefund_relate_jni.c
)

target_include_directories(klarbefund_jni PRIVATE
    "${CMAKE_CURRENT_SOURCE_DIR}/include"
)

target_compile_options(klarbefund_jni PRIVATE
    -std=c11
    -Wall
    -Wextra
    -Werror
    -fvisibility=hidden
    -fstack-protector-strong
)

target_link_options(klarbefund_jni PRIVATE
    -Wl,-z,max-page-size=16384
    -Wl,-z,relro
    -Wl,-z,now
)

target_link_libraries(klarbefund_jni
    relate_ffi
    log
    android
)
