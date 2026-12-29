//! BGRA half-resolution filter. The host owns and locks both disjoint bitmap buffers.
//! Windows x64 guarantees SSE2. Match two successive round-up averages in FrameReducer.
use std::arch::x86_64::*;

#[no_mangle]
pub unsafe extern "C" fn cage_half_bgra_v1(src: *const u8, ss: i32, dst: *mut u8, ds: i32,
                                         width: i32, height: i32) -> i32 {
    if src.is_null() || dst.is_null() || !(1..=32768).contains(&width)
        || !(1..=32768).contains(&height) || ss < width*8 || ds < width*4 { return 0; }
    let alpha = _mm_set1_epi32(0xff000000u32 as i32);
    for y in 0..height as usize {
        let top = src.add(2*y*ss as usize);
        let bottom = top.add(ss as usize);
        let out = dst.add(y*ds as usize);
        let mut x = 0;
        while x+4 <= width as usize {
            let pairs = |row: *const u8| {
                let a = _mm_loadu_si128(row.add(8*x).cast());
                let b = _mm_loadu_si128(row.add(8*x+16).cast());
                let even = _mm_shuffle_ps::<0x88>(_mm_castsi128_ps(a),_mm_castsi128_ps(b));
                let odd = _mm_shuffle_ps::<0xdd>(_mm_castsi128_ps(a),_mm_castsi128_ps(b));
                _mm_avg_epu8(_mm_castps_si128(even), _mm_castps_si128(odd))
            };
            let avg = _mm_avg_epu8(pairs(top),pairs(bottom));
            _mm_storeu_si128(out.add(x*4).cast(),_mm_or_si128(avg,alpha));
            x+=4;
        }
        for i in x..width as usize {
            for c in 0..3 {
                let avg = |row: *const u8| (*row.add(i*8+c) as u16 + *row.add(i*8+c+4) as u16 + 1)/2;
                *out.add(i*4+c) = ((avg(top)+avg(bottom)+1)/2) as u8;
            }
            *out.add(i*4+3) = 255;
        }
    }
    1
}
