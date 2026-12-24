pub mod mouse_hook;
pub mod selection;
pub mod window;
pub mod writeback;

use crate::models::{ScreenPoint, ScreenRect, ScreenSize};

pub fn place_toolbar(
    anchor: ScreenPoint,
    toolbar_size: ScreenSize,
    work_area: ScreenRect,
    gap: i32,
) -> ScreenPoint {
    let right_candidate = anchor.x as i64 + gap as i64;
    let left_candidate = anchor.x as i64 - gap as i64 - toolbar_size.width as i64;
    let below_candidate = anchor.y as i64 + gap as i64;
    let above_candidate = anchor.y as i64 - gap as i64 - toolbar_size.height as i64;

    // Prefer centered horizontally over anchor for QuickBar feel, clamping nicely inside work area
    let centered_x = anchor.x as i64 - (toolbar_size.width as i64 / 2);
    let x = if toolbar_size.width > 80 {
        centered_x
    } else if right_candidate + toolbar_size.width as i64 <= work_area.right() as i64 {
        right_candidate
    } else {
        left_candidate
    };

    // Prefer above selection if space exists, else below (avoids covering lines below cursor while reading)
    let y = if below_candidate + toolbar_size.height as i64 <= work_area.bottom() as i64 {
        below_candidate
    } else {
        above_candidate
    };

    ScreenPoint {
        x: clamp_axis(x, toolbar_size.width, work_area.x, work_area.width),
        y: clamp_axis(y, toolbar_size.height, work_area.y, work_area.height),
    }
}

pub fn place_result_window(
    anchor: ScreenPoint,
    panel_size: ScreenSize,
    work_area: ScreenRect,
    gap: i32,
) -> ScreenPoint {
    let margin = 12i64;
    let right_x = anchor.x as i64 + gap as i64;
    let left_x = anchor.x as i64 - gap as i64 - panel_size.width as i64;

    let right_fits = right_x + panel_size.width as i64 <= work_area.right() as i64 - margin;
    let left_fits = left_x >= work_area.x as i64 + margin;

    let x = if right_fits {
        right_x
    } else if left_fits {
        left_x
    } else {
        // Fallback: center horizontally around anchor inside the same monitor
        anchor.x as i64 - (panel_size.width as i64 / 2)
    };

    // Align top slightly above cursor so user's eyes stay horizontally level with selected text
    let y = if right_fits || left_fits {
        anchor.y as i64 - 72
    } else {
        let below_y = anchor.y as i64 + gap as i64;
        let above_y = anchor.y as i64 - gap as i64 - panel_size.height as i64;
        if below_y + panel_size.height as i64 <= work_area.bottom() as i64 - margin {
            below_y
        } else {
            above_y
        }
    };

    ScreenPoint {
        x: clamp_axis_margin(x, panel_size.width, work_area.x, work_area.width, margin),
        y: clamp_axis_margin(y, panel_size.height, work_area.y, work_area.height, margin),
    }
}

pub fn center_in_work_area(window_size: ScreenSize, work_area: ScreenRect) -> ScreenPoint {
    let x = work_area.x as i64 + (work_area.width as i64 - window_size.width as i64) / 2;
    let y = work_area.y as i64 + (work_area.height as i64 - window_size.height as i64) / 2;
    ScreenPoint {
        x: clamp_axis_margin(x, window_size.width, work_area.x, work_area.width, 8),
        y: clamp_axis_margin(y, window_size.height, work_area.y, work_area.height, 8),
    }
}

pub fn dip_to_physical(dip: f64, dpi: u32) -> i32 {
    let dpi = dpi.max(96) as f64;
    (dip * dpi / 96.0).ceil() as i32
}

fn clamp_axis(candidate: i64, window_len: i32, work_start: i32, work_len: i32) -> i32 {
    clamp_axis_margin(candidate, window_len, work_start, work_len, 6)
}

fn clamp_axis_margin(
    candidate: i64,
    window_len: i32,
    work_start: i32,
    work_len: i32,
    margin: i64,
) -> i32 {
    if window_len >= work_len {
        return work_start;
    }
    let min_v = work_start as i64 + margin;
    let max_v = (work_start as i64 + work_len as i64 - window_len as i64 - margin).max(min_v);
    candidate.clamp(min_v, max_v) as i32
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn places_inside_work_area_when_near_edge() {
        let area = ScreenRect {
            x: 0,
            y: 0,
            width: 1920,
            height: 1040,
        };
        let pos = place_toolbar(
            ScreenPoint { x: 1900, y: 1020 },
            ScreenSize {
                width: 360,
                height: 48,
            },
            area,
            10,
        );
        assert!(pos.x >= 0 && pos.x + 360 <= 1920);
        assert!(pos.y >= 0 && pos.y + 48 <= 1040);
    }

    #[test]
    fn result_window_follows_secondary_monitor_right_and_left() {
        // Right-side secondary monitor (1920..3840)
        let right_mon = ScreenRect {
            x: 1920,
            y: 0,
            width: 1920,
            height: 1040,
        };
        let panel = ScreenSize {
            width: 480,
            height: 580,
        };
        // Anchor on left half of secondary monitor -> places to the right of cursor
        let p1 = place_result_window(ScreenPoint { x: 2300, y: 400 }, panel, right_mon, 18);
        assert_eq!(p1.x, 2318);
        assert!(p1.x >= right_mon.x && p1.x + panel.width <= right_mon.right());

        // Anchor near right edge of secondary monitor -> flips to the left of cursor
        let p2 = place_result_window(ScreenPoint { x: 3650, y: 400 }, panel, right_mon, 18);
        assert_eq!(p2.x, 3650 - 18 - 480);
        assert!(p2.x >= right_mon.x && p2.x + panel.width <= right_mon.right());

        // Left-side secondary monitor with negative X (-1920..0)
        let left_mon = ScreenRect {
            x: -1920,
            y: 0,
            width: 1920,
            height: 1040,
        };
        let p3 = place_result_window(ScreenPoint { x: -1700, y: 950 }, panel, left_mon, 18);
        assert_eq!(p3.x, -1682);
        assert!(p3.y >= left_mon.y && p3.y + panel.height <= left_mon.bottom());
    }

    #[test]
    fn scales_dip_with_dpi() {
        assert_eq!(dip_to_physical(100.0, 96), 100);
        assert_eq!(dip_to_physical(100.0, 144), 150);
    }
}
