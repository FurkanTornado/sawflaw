import 'package:flutter/material.dart';
import 'package:flutter_map/flutter_map.dart';
import 'package:latlong2/latlong.dart';
import 'package:url_launcher/url_launcher.dart';

import '../api/sawflaw_api_client.dart';
import '../theme/app_theme.dart';

class SawFlawMap extends StatelessWidget {
  const SawFlawMap({
    super.key,
    required this.config,
    this.initialCenter = const LatLng(39, 35),
    this.initialZoom = 6.1,
    this.reports = const [],
    this.selectedReportId,
    this.selectedPoint,
    this.mapController,
    this.onMapTap,
    this.onReportTap,
    this.fitReports = false,
    this.showDensity = false,
    this.showConfirmations = false,
  });

  final SawFlawConfig config;
  final LatLng initialCenter;
  final double initialZoom;
  final List<PublicReport> reports;
  final String? selectedReportId;
  final LatLng? selectedPoint;
  final MapController? mapController;
  final void Function(LatLng point)? onMapTap;
  final void Function(PublicReport report)? onReportTap;

  /// İlk açılışta kamerayı tüm kayıtlar görünecek şekilde konumlandırır.
  final bool fitReports;
  final bool showDensity, showConfirmations;

  @override
  Widget build(BuildContext context) => FlutterMap(
    mapController: mapController,
    options: MapOptions(
      initialCenter: initialCenter,
      initialZoom: initialZoom,
      initialCameraFit: fitReports && reports.isNotEmpty
          ? CameraFit.coordinates(
              coordinates: [
                for (final report in reports)
                  LatLng(report.latitude, report.longitude),
              ],
              // İşaretler koordinatın üstüne çizildiği için üst pay daha geniş.
              padding: const EdgeInsets.fromLTRB(28, 52, 28, 20),
              maxZoom: 14,
            )
          : null,
      onTap: onMapTap == null ? null : (_, point) => onMapTap!(point),
    ),
    children: [
      if (config.tileUrlTemplate.isNotEmpty)
        TileLayer(
          urlTemplate: config.tileUrlTemplate,
          userAgentPackageName: 'com.sawflaw.sawflaw',
        )
      else
        const ColoredBox(color: SawFlawColors.mapCanvas),
      if (reports.isNotEmpty || selectedPoint != null)
        MarkerLayer(
          markers: [
            for (final report in reports)
              Marker(
                point: LatLng(report.latitude, report.longitude),
                width: 40,
                height: 48,
                alignment: Alignment.topCenter,
                child: Semantics(
                  button: true,
                  label: 'Yayımlanmış çukur kaydı',
                  child: IconButton(
                    tooltip: 'Çukur kaydını seç',
                    padding: EdgeInsets.zero,
                    onPressed: onReportTap == null
                        ? null
                        : () => onReportTap!(report),
                    icon: showDensity || showConfirmations
                        ? CircleAvatar(
                            radius: 15,
                            child: Text(
                              '${showDensity ? report.density : report.confirmingUsers}',
                              style: const TextStyle(fontSize: 11),
                            ),
                          )
                        : Icon(
                            Icons.location_on,
                            size: 38,
                            color: report.id == selectedReportId
                                ? SawFlawColors.amber
                                : SawFlawColors.blue,
                          ),
                  ),
                ),
              ),
            if (selectedPoint != null)
              Marker(
                point: selectedPoint!,
                width: 42,
                height: 42,
                child: const DecoratedBox(
                  decoration: BoxDecoration(
                    color: SawFlawColors.paleBlue,
                    shape: BoxShape.circle,
                  ),
                  child: Icon(
                    Icons.my_location,
                    color: SawFlawColors.blue,
                    size: 22,
                  ),
                ),
              ),
          ],
        ),
      SimpleAttributionLayer.singleLink(
        text: config.tileAttribution,
        onTap: () => launchUrl(
          Uri.parse(config.tileAttributionUrl),
          mode: LaunchMode.externalApplication,
        ),
      ),
    ],
  );
}
