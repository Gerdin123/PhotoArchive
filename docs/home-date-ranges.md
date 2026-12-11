# Home date ranges

The **Date range** section on Home's **Search** tab accepts optional **From date** and **Through date** values in `yyyy-MM-dd` format. Both endpoints are inclusive. Leaving one endpoint empty gives an open-ended range. A photo's recorded timestamp and offset are converted to the current computer's timezone before its calendar day is compared, including daylight-saving transitions. Cards and available year/decade suggestions use local dates as well.

The custom range intersects with the existing year or decade filter, alongside tags, media, and the other Search filters. The existing year-over-decade precedence is retained when both period fields have valid values. An empty intersection returns no matching photos. Photos without a taken date remain visible without date filters and are excluded when a date range or period is active.

The affected field describes whether the input has an invalid format, an impossible calendar date, or an end date before the start date. The result count indicates that the gallery still shows the last valid range. The displayed page and applied filter chips stay in place until the input is valid. Date chips can remove either endpoint, and Reset clears both. Values survive navigation back from Edit and runtime language changes.

Tests cover timezone-offset day boundaries, 23-hour and 25-hour days, final fractional-second timestamps, open bounds, unknown dates, year/decade boundaries, combined filters, validation, paging preservation, reset, localization, and keyboard interaction. Reviewed captures include valid ranges and validation errors.
