#include <WiFi.h>
#include <WebSocketsServer.h>

// --- Configuration ---
const char* ssid     = "iotdemo";     // Change to your Wi-Fi Name
const char* password = "password123"; // Change to your Wi-Fi Password

// Pin Definitions
const int SOIL_MOISTURE_PIN = 34; // Analog pin for soil moisture
const int WATER_FLOW_PIN = 4;     // Digital pin with interrupt for water flow

// Calibration Boundaries (Test your sensor in air vs water to refine these)
const int AIR_VALUE = 3200;       // Raw value when completely dry
const int WATER_VALUE = 1000;     // Raw value when submerged in water

// Telemetry Variables
volatile int pulseCount = 0;
float flowRate = 0.0;
unsigned long oldTime = 0;
const float calibrationFactor = 7.5; 

// WebSocket Server on Port 81
WebSocketsServer webSocket = WebSocketsServer(81);

void IRAM_ATTR pulseCounter() {
  pulseCount++;
}

void setup() {
  Serial.begin(115200);
  
  pinMode(SOIL_MOISTURE_PIN, INPUT);
  pinMode(WATER_FLOW_PIN, INPUT_PULLUP);
  attachInterrupt(digitalPinToInterrupt(WATER_FLOW_PIN), pulseCounter, FALLING);

  // Establish Network Connection
  WiFi.begin(ssid, password);
  while (WiFi.status() != WL_CONNECTED) {
    delay(500);
    Serial.print(".");
  }
  Serial.println("\nWi-Fi Connected!");
  Serial.print("ESP32 IP Address: ");
  Serial.println(WiFi.localIP()); // Look at your Serial Monitor for this IP!

  // Spin up WebSockets
  webSocket.begin();
}

void loop() {
  webSocket.loop();

  // Broadcast data packet once every second
  if ((millis() - oldTime) > 1000) {
    detachInterrupt(digitalPinToInterrupt(WATER_FLOW_PIN));
    
    // 1. Process Soil Moisture & Map to Percentage
    int soilMoistureRaw = analogRead(SOIL_MOISTURE_PIN);
    int moisturePercent = map(soilMoistureRaw, AIR_VALUE, WATER_VALUE, 0, 100);
    moisturePercent = constrain(moisturePercent, 0, 100); // Guard rails

    // 2. Process Water Flow
    flowRate = ((1000.0 / (millis() - oldTime)) * pulseCount) / calibrationFactor;
    oldTime = millis();
    
    // 3. Construct Unified Telemetry Payload
    String jsonPayload = "{";
    jsonPayload += "\"moisture\":" + String(moisturePercent) + ",";
    jsonPayload += "\"flow\":" + String(flowRate, 2) + ",";
    jsonPayload += "\"valveAngle\":0"; // Simulated static position
    jsonPayload += "}";

    // 4. Push data to all connected web clients
    webSocket.broadcastTXT(jsonPayload);
    Serial.println("Broadcasted payload: " + jsonPayload);
    
    pulseCount = 0;
    attachInterrupt(digitalPinToInterrupt(WATER_FLOW_PIN), pulseCounter, FALLING);
  }
}
