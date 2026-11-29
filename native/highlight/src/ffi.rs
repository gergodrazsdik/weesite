//! The C interface the .NET app calls through P/Invoke (ADR 0012): highlighting a block, the
//! languages as JSON, and freeing what either handed out. A panic never crosses it.

use std::panic::{AssertUnwindSafe, catch_unwind};
use std::time::Duration;

use crate::{Stop, find, highlight, languages_json};

/// The result of [`weesite_highlight`], for the caller to read and then free with
/// [`weesite_highlight_free`].
#[repr(C)]
pub struct HighlightResult {
    /// The HTML, UTF-8, not terminated.
    pub html: *mut u8,
    /// Its length in bytes.
    pub html_len: usize,
    /// How long highlighting took, in microseconds.
    pub spent_micros: u64,
    /// Why colouring stopped before the end: 0 it didn't, 1 a line too long, 2 out of time, 3 the
    /// syntax failed.
    pub stop: u32,
}

/// The result codes of the C interface.
const OK: i32 = 0;
const UNKNOWN_LANGUAGE: i32 = 1;
const BAD_ARGUMENTS: i32 = -1;
const FAILED: i32 = -2;

/// Highlights a block of code in a language (a fence name).
///
/// Returns 0 with `result` filled in, 1 when no syntax answers to the language (nothing to free),
/// -1 for a null pointer or text that isn't UTF-8, -2 when highlighting panicked. A panic never
/// crosses this boundary.
///
/// # Safety
///
/// `language` and `code` must point to `language_len` and `code_len` readable bytes (either may be
/// null when its length is 0), and `result` to a writable [`HighlightResult`].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn weesite_highlight(
    language: *const u8,
    language_len: usize,
    code: *const u8,
    code_len: usize,
    budget_micros: u64,
    max_line_chars: u32,
    result: *mut HighlightResult,
) -> i32 {
    if result.is_null() {
        return BAD_ARGUMENTS;
    }

    // SAFETY: the caller passes readable buffers of these lengths, or null with a length of 0.
    let (Some(language), Some(code)) = (unsafe { text(language, language_len) }, unsafe {
        text(code, code_len)
    }) else {
        return BAD_ARGUMENTS;
    };

    let outcome = catch_unwind(AssertUnwindSafe(|| {
        find(language).map(|syntax| {
            highlight(
                syntax,
                code,
                Duration::from_micros(budget_micros),
                max_line_chars as usize,
            )
        })
    }));
    match outcome {
        Ok(Some(highlighted)) => {
            let (html, html_len) = into_raw(highlighted.html);
            let written = HighlightResult {
                html,
                html_len,
                spent_micros: u64::try_from(highlighted.spent.as_micros()).unwrap_or(u64::MAX),
                stop: match highlighted.stop {
                    None => 0,
                    Some(Stop::TooLong) => 1,
                    Some(Stop::OutOfTime) => 2,
                    Some(Stop::Failed) => 3,
                },
            };
            // SAFETY: the caller passes a writable HighlightResult.
            unsafe { result.write(written) };
            OK
        }
        Ok(None) => UNKNOWN_LANGUAGE,
        Err(_) => FAILED,
    }
}

/// Gives the languages as UTF-8 JSON (see [`languages_json`]), to free with
/// [`weesite_highlight_free`]. Returns 0, -1 for a null pointer, or -2 when it panicked.
///
/// # Safety
///
/// `json` and `json_len` must be writable.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn weesite_highlight_languages(
    json: *mut *mut u8,
    json_len: *mut usize,
) -> i32 {
    if json.is_null() || json_len.is_null() {
        return BAD_ARGUMENTS;
    }

    match catch_unwind(languages_json) {
        Ok(text) => {
            let (pointer, length) = into_raw(text);
            // SAFETY: the caller passes writable pointers.
            unsafe {
                json.write(pointer);
                json_len.write(length);
            }
            OK
        }
        Err(_) => FAILED,
    }
}

/// Frees text this library handed out.
///
/// # Safety
///
/// `text` and `len` must come from one result of this library, and be freed once; null is ignored.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn weesite_highlight_free(text: *mut u8, len: usize) {
    if !text.is_null() {
        // SAFETY: the pointer and length came from into_raw, so they make up a boxed slice.
        drop(unsafe { Box::from_raw(std::ptr::slice_from_raw_parts_mut(text, len)) });
    }
}

// SAFETY (for callers): `pointer` is null with a length of 0, or points to `len` readable bytes.
unsafe fn text<'a>(pointer: *const u8, len: usize) -> Option<&'a str> {
    if len == 0 {
        return Some("");
    }

    if pointer.is_null() {
        return None;
    }

    // SAFETY: the caller's promise above.
    std::str::from_utf8(unsafe { std::slice::from_raw_parts(pointer, len) }).ok()
}

fn into_raw(text: String) -> (*mut u8, usize) {
    let bytes = text.into_bytes().into_boxed_slice();
    let len = bytes.len();
    (Box::into_raw(bytes).cast::<u8>(), len)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_c_interface_highlights_frees_and_refuses_what_it_should() {
        let language = "cs";
        let code = "var a = 1;";
        let mut result = HighlightResult {
            html: std::ptr::null_mut(),
            html_len: 0,
            spent_micros: 0,
            stop: 9,
        };

        // SAFETY: valid buffers and a writable result.
        let status = unsafe {
            weesite_highlight(
                language.as_ptr(),
                language.len(),
                code.as_ptr(),
                code.len(),
                5_000_000,
                1_000,
                &mut result,
            )
        };
        assert_eq!(status, OK);
        assert_eq!(result.stop, 0);
        // SAFETY: the library just handed out this buffer.
        let html = unsafe {
            std::str::from_utf8(std::slice::from_raw_parts(result.html, result.html_len))
                .unwrap()
                .to_owned()
        };
        assert!(html.contains("hl-keyword"), "{html}");
        // SAFETY: freed once, as handed out.
        unsafe { weesite_highlight_free(result.html, result.html_len) };

        let unknown = "nope";
        // SAFETY: as above.
        let status = unsafe {
            weesite_highlight(
                unknown.as_ptr(),
                unknown.len(),
                code.as_ptr(),
                code.len(),
                5_000_000,
                1_000,
                &mut result,
            )
        };
        assert_eq!(status, UNKNOWN_LANGUAGE);

        let invalid = [0xff_u8, 0xfe];
        // SAFETY: as above; the bytes aren't UTF-8 on purpose.
        let status = unsafe {
            weesite_highlight(
                language.as_ptr(),
                language.len(),
                invalid.as_ptr(),
                invalid.len(),
                5_000_000,
                1_000,
                &mut result,
            )
        };
        assert_eq!(status, BAD_ARGUMENTS);

        // SAFETY: a null result is refused before anything is read.
        let status = unsafe {
            weesite_highlight(
                language.as_ptr(),
                language.len(),
                code.as_ptr(),
                code.len(),
                1,
                1,
                std::ptr::null_mut(),
            )
        };
        assert_eq!(status, BAD_ARGUMENTS);
    }
}
