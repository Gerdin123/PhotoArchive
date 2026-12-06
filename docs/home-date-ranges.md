# Home date ranges

Home accepts optional **From date** and **Through date** values in `yyyy-MM-dd` format. Both endpoints are inclusive. Leaving one endpoint empty gives an open-ended range. A photo's recorded timestamp and offset are converted to the current computer's timezone before its calendar day is compared, including daylight-saving transitions. Cards and available year/decade suggestions use local dates as well.

The custom range intersects with the existing year or decade filter, alongside tags, status, media, and the other Home filters. The existing year-over-decade precedence is retained when both period fields have valid values. An empty intersection returns no matching photos. Photos without a taken date remain visible without date filters and are excluded when a date range or period is active.

Invalid or reversed date input shows a localized inline error. It leaves the displayed page and applied filter chips intact until valid filters are applied. Date chips can remove either endpoint, and Reset clears both. Values survive navigation back from Edit and runtime language changes.

Tests cover timezone-offset day boundaries, 23-hour and 25-hour days, final fractional-second timestamps, open bounds, unknown dates, year/decade boundaries, combined filters, validation, paging preservation, reset, localization, and keyboard interaction. Reviewed captures include valid ranges and validation errors.
