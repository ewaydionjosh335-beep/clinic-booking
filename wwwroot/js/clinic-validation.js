(function ($) {
    if (!$.validator || !$.validator.unobtrusive) {
        return;
    }

    function parseLocalDateTime(value) {
        if (!value) {
            return null;
        }
        var match = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})(?::(\d{2}))?$/.exec(value);
        if (!match) {
            return null;
        }
        return new Date(
            Number(match[1]),
            Number(match[2]) - 1,
            Number(match[3]),
            Number(match[4]),
            Number(match[5]),
            Number(match[6] || 0)
        );
    }

    function todayIsoDate() {
        var now = new Date();
        var m = String(now.getMonth() + 1).padStart(2, "0");
        var d = String(now.getDate()).padStart(2, "0");
        return now.getFullYear() + "-" + m + "-" + d;
    }

    $.validator.addMethod("notinfuture", function (value, element) {
        if (this.optional(element)) {
            return true;
        }
        return value <= todayIsoDate();
    });
    $.validator.unobtrusive.adapters.addBool("notinfuture");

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
        var dt = parseLocalDateTime(value);
        return dt !== null && dt > new Date();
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
        var start = parseLocalDateTime(startVal);
        var end = parseLocalDateTime(value);
        return start !== null && end !== null && end > start;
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
        var start = parseLocalDateTime(startVal);
        var end = parseLocalDateTime(value);
        if (!start || !end || end <= start) {
            return true;
        }
        var minutes = (end - start) / 60000;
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
        var dt = parseLocalDateTime(value);
        if (!dt || dt.getDay() === 0) {
            return false;
        }
        var minutes = dt.getHours() * 60 + dt.getMinutes();
        if (minutes < 8 * 60 || minutes > 17 * 60) {
            return false;
        }
        if (params && params.other) {
            var otherVal = $(params.other).val();
            if (otherVal) {
                var other = parseLocalDateTime(otherVal);
                if (other && other.toDateString() !== dt.toDateString()) {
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
