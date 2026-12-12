(function ($) {
    if (!$.validator || !$.validator.unobtrusive) {
        return;
    }

    var pageLoadedClientMs = Date.now();

    // Parse datetime-local values as pure wall-clock components in UTC milliseconds
    // so day-of-week, hours, duration, and same-day checks never depend on device TZ or DST.
    function parseWallClockMs(value) {
        if (!value) {
            return null;
        }
        var match = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})(?::(\d{2}))?$/.exec(value);
        if (!match) {
            return null;
        }
        var year = Number(match[1]);
        var month = Number(match[2]);
        var day = Number(match[3]);
        var hour = Number(match[4]);
        var minute = Number(match[5]);
        var second = Number(match[6] || 0);
        var ms = Date.UTC(year, month - 1, day, hour, minute, second);
        var check = new Date(ms);
        if (check.getUTCFullYear() !== year ||
            check.getUTCMonth() !== month - 1 ||
            check.getUTCDate() !== day ||
            check.getUTCHours() !== hour ||
            check.getUTCMinutes() !== minute ||
            check.getUTCSeconds() !== second) {
            return null;
        }
        return ms;
    }

    function getClinicNow() {
        var body = document.body;
        var tz = (body && body.getAttribute("data-clinic-tz")) || "Asia/Manila";
        var serverUtcAttr = body && body.getAttribute("data-clinic-now-utc-ms");
        var serverUtcMs = serverUtcAttr !== null && serverUtcAttr !== "" ? Number(serverUtcAttr) : NaN;
        var offsetAttr = body && body.getAttribute("data-clinic-offset-minutes");
        var offsetMinutes = offsetAttr !== null && offsetAttr !== "" ? Number(offsetAttr) : 480;

        var elapsedMs = Math.max(0, Date.now() - pageLoadedClientMs);
        var nowUtcMs = Number.isFinite(serverUtcMs) ? serverUtcMs + elapsedMs : Date.now();

        try {
            var formatter = new Intl.DateTimeFormat("en-US", {
                timeZone: tz,
                year: "numeric",
                month: "2-digit",
                day: "2-digit",
                hour: "2-digit",
                minute: "2-digit",
                second: "2-digit",
                hourCycle: "h23"
            });
            var parts = formatter.formatToParts(new Date(nowUtcMs));
            var map = {};
            for (var i = 0; i < parts.length; i++) {
                map[parts[i].type] = parts[i].value;
            }
            var year = Number(map.year);
            var month = Number(map.month);
            var day = Number(map.day);
            var hour = Number(map.hour) % 24;
            var minute = Number(map.minute);
            var second = Number(map.second);
            return {
                isoDate: String(year).padStart(4, "0") + "-" +
                    String(month).padStart(2, "0") + "-" +
                    String(day).padStart(2, "0"),
                wallClockMs: Date.UTC(year, month - 1, day, hour, minute, second)
            };
        } catch (e) {
            var fallbackMs = nowUtcMs + (Number.isFinite(offsetMinutes) ? offsetMinutes : 480) * 60000;
            var d = new Date(fallbackMs);
            var fYear = d.getUTCFullYear();
            var fMonth = d.getUTCMonth() + 1;
            var fDay = d.getUTCDate();
            return {
                isoDate: String(fYear).padStart(4, "0") + "-" +
                    String(fMonth).padStart(2, "0") + "-" +
                    String(fDay).padStart(2, "0"),
                wallClockMs: Date.UTC(fYear, fMonth - 1, fDay, d.getUTCHours(), d.getUTCMinutes(), d.getUTCSeconds())
            };
        }
    }

    function isSameUtcDate(msA, msB) {
        var a = new Date(msA);
        var b = new Date(msB);
        return a.getUTCFullYear() === b.getUTCFullYear() &&
            a.getUTCMonth() === b.getUTCMonth() &&
            a.getUTCDate() === b.getUTCDate();
    }

    $.validator.addMethod("notinfuture", function (value, element, params) {
        if (this.optional(element)) {
            return true;
        }
        var maxDate = (params && params.max) ? params.max : getClinicNow().isoDate;
        if (document.body && document.body.hasAttribute("data-clinic-tz")) {
            var liveClinicDate = getClinicNow().isoDate;
            if (liveClinicDate > maxDate) {
                maxDate = liveClinicDate;
            }
        }
        return value <= maxDate;
    });
    $.validator.unobtrusive.adapters.add("notinfuture", ["max"], function (options) {
        options.rules["notinfuture"] = { max: options.params.max };
        options.messages["notinfuture"] = options.message;
    });

    $.validator.addMethod("futuretime", function (value, element, params) {
        if (this.optional(element)) {
            return true;
        }
        if (params && params.origstart && params.end) {
            var currentEnd = $(params.end).val();
            if (value === params.origstart && currentEnd === params.origend) {
                return true;
            }
        }
        var wallMs = parseWallClockMs(value);
        return wallMs !== null && wallMs > getClinicNow().wallClockMs;
    });
    $.validator.unobtrusive.adapters.add("futuretime", ["origstart", "origend", "end"], function (options) {
        options.rules["futuretime"] = {
            origstart: options.params.origstart,
            origend: options.params.origend,
            end: options.params.end
        };
        options.messages["futuretime"] = options.message;
    });

    $.validator.addMethod("afterstart", function (value, element, params) {
        if (this.optional(element)) {
            return true;
        }
        var startVal = $(params.other).val();
        if (!startVal) {
            return true;
        }
        var startMs = parseWallClockMs(startVal);
        var endMs = parseWallClockMs(value);
        return startMs !== null && endMs !== null && endMs > startMs;
    });
    $.validator.unobtrusive.adapters.add("afterstart", ["other"], function (options) {
        options.rules["afterstart"] = { other: options.params.other };
        options.messages["afterstart"] = options.message;
    });

    $.validator.addMethod("duration", function (value, element, params) {
        if (this.optional(element)) {
            return true;
        }
        var startVal = $(params.other).val();
        if (!startVal) {
            return true;
        }
        var startMs = parseWallClockMs(startVal);
        var endMs = parseWallClockMs(value);
        if (startMs === null || endMs === null || endMs <= startMs) {
            return true;
        }
        var minutes = (endMs - startMs) / 60000;
        return minutes >= 15 && minutes <= 120;
    });
    $.validator.unobtrusive.adapters.add("duration", ["other"], function (options) {
        options.rules["duration"] = { other: options.params.other };
        options.messages["duration"] = options.message;
    });

    $.validator.addMethod("clinichours", function (value, element, params) {
        if (this.optional(element)) {
            return true;
        }
        var wallMs = parseWallClockMs(value);
        if (wallMs === null) {
            return false;
        }
        var dt = new Date(wallMs);
        if (dt.getUTCDay() === 0) {
            return false;
        }
        var minutes = dt.getUTCHours() * 60 + dt.getUTCMinutes();
        if (minutes < 8 * 60 || minutes > 17 * 60) {
            return false;
        }
        if (params && params.other) {
            var otherVal = $(params.other).val();
            if (otherVal) {
                var otherMs = parseWallClockMs(otherVal);
                if (otherMs !== null && !isSameUtcDate(otherMs, wallMs)) {
                    return false;
                }
            }
        }
        return true;
    });
    $.validator.unobtrusive.adapters.add("clinichours", ["other"], function (options) {
        options.rules["clinichours"] = { other: options.params.other };
        options.messages["clinichours"] = options.message;
    });

    $(function () {
        $("[data-val-clinichours-other]").on("change", function () {
            var otherSelector = $(this).data("val-clinichours-other");
            var $other = $(otherSelector);
            if ($other.length && $other.val()) {
                $other.valid();
            }
        });
    });
})(jQuery);
