#!/usr/bin/env bash
# Called by build_media.py from a fresh working directory with the pinned toolchain.
set -euo pipefail
root=$(pwd -W)
prefix="$root/prefix"
# Run POSIX configure scripts with Git Bash and compile with the portable toolchain.
export PATH="/usr/bin:$(cygpath -u "$root")/w64devkit/bin:$(cygpath -u "$root")/nasm/nasm-2.16.03:$PATH"
export PKG_CONFIG_PATH="$prefix/lib/pkgconfig"
mkdir -p "$prefix/lib/pkgconfig" "$prefix/include" "$prefix/bin"
jobs=${NUMBER_OF_PROCESSORS:-4}
(( jobs <= 12 )) || jobs=12
if [[ ! -s "$prefix/lib/libz.a" ]]; then (
    cd zlib-*
    make -f win32/Makefile.gcc -j"$jobs" libz.a
    cp libz.a "$prefix/lib/"
    cp zlib.h zconf.h "$prefix/include/"
); fi
if [[ ! -s "$prefix/lib/libx264.a" ]]; then (
    cd x264-*
    bash ./configure --host=x86_64-w64-mingw32 --enable-static --disable-cli --disable-opencl --prefix="$prefix"
    make -j"$jobs"
    make install-lib-static install-lib-dev
); fi
(
    cd FFmpeg-*
    # Source archives have no .git directory. Keep Git from reporting the parent app's revision.
    cp RELEASE VERSION
    CFLAGS="-I$prefix/include" LDFLAGS="-static -L$prefix/lib" \
    bash ./configure --target-os=mingw32 --arch=x86_64 --cc=gcc --disable-shared --enable-static \
        --disable-debug --disable-doc --disable-autodetect --disable-network --disable-ffplay \
        --disable-everything --enable-ffmpeg --enable-ffprobe --enable-gpl --enable-libx264 --enable-zlib \
        --enable-protocol=file,pipe --enable-indev=lavfi \
        --enable-demuxer=mov,h264,image2,png_pipe,pcm_s16le,aac,wav,rawvideo,mpegts,concat \
        --enable-muxer=mp4,mov,h264,pcm_s16le,rawvideo,image2,null,wav,framemd5,mpegts \
        --enable-encoder=libx264,aac,pcm_s16le,rawvideo,wrapped_avframe,png,s302m,flac \
        --enable-decoder=h264,hevc,aac,pcm_s16le,pcm_alaw,pcm_mulaw,png,mjpeg,mpeg4,rawvideo,wrapped_avframe,s302m,flac \
        --enable-parser=h264,hevc,aac,mjpeg,mpeg4video,png,flac \
        --enable-bsf=noise,setts,h264_mp4toannexb,aac_adtstoasc \
        --enable-filter=scale,pad,hstack,null,format,setsar,trim,tpad,fps,setpts,aresample,aformat,atrim,asetpts,apad,anullsrc,color,sine,testsrc,testsrc2,crop,select,showinfo,anull,volume,ametadata,astats
    make V=1 -j"$jobs" ffmpeg.exe ffprobe.exe
    cp ffmpeg.exe ffprobe.exe "$prefix/bin/"
)
