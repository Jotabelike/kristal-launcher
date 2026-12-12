cmake_minimum_required(VERSION 3.25)
project(KristalNotifications LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 23)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_VISIBILITY_PRESET hidden)

add_library(${PROJECT_NAME} SHARED Notifications.cpp)
add_subdirectory("$ENV{GEODE_SDK}" "${CMAKE_CURRENT_BINARY_DIR}/geode")
target_link_libraries(${PROJECT_NAME} shell32 ole32)
setup_geode_mod(${PROJECT_NAME} DONT_INSTALL)
