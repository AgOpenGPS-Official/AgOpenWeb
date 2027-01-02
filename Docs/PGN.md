# AOG message format

An AOG message of length `n` has the following general format:

<table>
    <thead>
        <tr>
            <th nowrap align=center>Byte 0</th>
            <th nowrap align=center>Byte 1</th>
            <th nowrap align=center>Byte 2</th>
            <th nowrap align=center>Byte 3</th>
            <th nowrap align=center>Byte 4</th>
            <th nowrap align=center>...</th>
            <th nowrap align=center>Byte n-1</th>
        </tr>
    </thead>
    <tbody>
        <tr>
            <td align=center>0x80</td>
            <td align=center>0x81</td>
            <td align=center>Src</td>
            <td align=center>PGN</td>
            <td align=center>Len</td>
            <td align=center>Data</td>
            <td align=center>CRC</td>
        </tr>
    </tbody>
</table>

- The first two bytes consist of the preamble 0x80 & 0x81 to identify AOG messages.
- **Src**: The source (sender) of the message.
- **PGN**: The message identifier (Parameter Group Number) listed below.
- **Len**: The length of the message (only counting **Data** in bytes).
- **Data**: The actual data corresponding to the respective **PGN**.
- **CRC**: Checksum of the message (sum of byte 2 - n-2). A module's message with a wrong one is not used, as in
  AgOpenGPS; the hellos (126, 123, 121) and the scan reply (203) are taken whatever theirs is.

# PGN list

## Steer Module

IP = 192.168.5.126<br>
Hello = 126<br>
Port = 5126<br>
00 00 56 00 00 7E<br>


<table>
    <thead>
        <tr>
            <th nowrap align=center>PGN Name</th>
            <th nowrap align=center>Src</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>PGN</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>Len</th>
            <th nowrap align=center>Byte 5</th>
            <th nowrap align=center>Byte 6</th>
            <th nowrap align=center>Byte 7</th>
            <th nowrap align=center>Byte 8</th>
            <th nowrap align=center>Byte 9</th>
            <th nowrap align=center>Byte 10</th>
            <th nowrap align=center>Byte 11</th>
            <th nowrap align=center>Byte 12</th>
            <th nowrap align=center>Byte 13</th>
        </tr>
    </thead>
    <tbody>
        <tr>
            <td align=center>Steer Data</td>
            <td align=center>7F</td>
            <td align=center>127</td>
            <td align=center>FE</td>
            <td align=center>254</td>
            <td align=center>8</td>
            <td align=center colspan=2>Speed</td>
            <td align=center>Status</td>
            <td align=center colspan=2>steerAngle</td>
            <td align=center>xte</td>
            <td align=center>SC1to8</td>
            <td align=center>SC9to16</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>Steer Settings</td>
            <td align=center>7F</td>
            <td align=center>127</td>
            <td align=center>FC</td>
            <td align=center>252</td>
            <td align=center>8</td>
            <td align=center>gainP</td>
            <td align=center>highPWM</td>
            <td align=center>lowPWM</td>
            <td align=center>minPWM</td>
            <td align=center>countsPerDeg</td>
            <td align=center colspan=2>steerOffset</td>
            <td align=center>ackermanFix</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>Steer Config</td>
            <td align=center>7F</td>
            <td align=center>127</td>
            <td align=center>FB</td>
            <td align=center>251</td>
            <td align=center>8</td>
            <td align=center>set0</td>
            <td align=center>pulseCount</td>
            <td align=center>minSpeed</td>
            <td align=center>sett1</td>
            <td align=center>***</td>
            <td align=center>***</td>
            <td align=center>***</td>
            <td align=center>***</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>From AutoSteer</td>
            <td align=center>7E</td>
            <td align=center>126</td>
            <td align=center>FD</td>
            <td align=center>253</td>
            <td align=center>8</td>
            <td align=center colspan=2>ActualSteerAngle * 100</td>
            <td align=center colspan=2>IMU Heading Hi/Lo</td>
            <td align=center colspan=2>IMU Roll Hi/Lo</td>
            <td align=center>Switch</td>
            <td align=center>PWMDisplay</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>From Autosteer 2</td>
            <td align=center>7E</td>
            <td align=center>127</td>
            <td align=center>FA</td>
            <td align=center>250</td>
            <td align=center>8</td>
            <td align=center>Sensor Value</td>
            <td align=center>***</td>
            <td align=center>***</td>
            <td align=center>***</td>
            <td align=center>***</td>
            <td align=center>***</td>
            <td align=center>***</td>
            <td align=center>***</td>
            <td align=center>CRC</td>
        </tr>
    </tbody>
</table>

<br>
<br>

## Machine Module

IP = 192.168.5.123<br>
Hello = 123<br>
Port = 5123<br>
00 00 56 00 00 7B<br>

<table>
    <thead>
        <tr>
            <th nowrap align=center>PGN Name</th>
            <th nowrap align=center>Src</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>PGN</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>Len</th>
            <th nowrap align=center>Byte 5</th>
            <th nowrap align=center>Byte 6</th>
            <th nowrap align=center>Byte 7</th>
            <th nowrap align=center>Byte 8</th>
            <th nowrap align=center>Byte 9</th>
            <th nowrap align=center>Byte 10</th>
            <th nowrap align=center>Byte 11</th>
            <th nowrap align=center>Byte 12</th>
            <th nowrap align=center>Byte 13</th>
            <th nowrap align=center>Byte 14</th>
            <th nowrap align=center>Byte 15</th>
            <th nowrap align=center>Byte 16</th>
            <th nowrap align=center>Byte 17</th>
            <th nowrap align=center>Byte 18</th>
            <th nowrap align=center>Byte 19</th>
            <th nowrap align=center>Byte 20</th>
            <th nowrap align=center>Byte 21</th>
            <th nowrap align=center>Byte 22</th>
            <th nowrap align=center>Byte 23</th>
            <th nowrap align=center>Byte 24</th>
            <th nowrap align=center>Byte 25</th>
            <th nowrap align=center>Byte 26</th>
            <th nowrap align=center>Byte 27</th>
            <th nowrap align=center>Byte 28</th>
            <th nowrap align=center>Byte 29</th>
            <th nowrap align=center>Byte 30</th>
            <th nowrap align=center>Byte 31</th>
            <th nowrap align=center>Byte 32</th>
            <th nowrap align=center>Byte 33</th>
            <th nowrap align=center>Byte 34</th>
            <th nowrap align=center>Byte 35</th>
            <th nowrap align=center>Byte 36</th>
            <th nowrap align=center>Byte 37</th>
            <th nowrap align=center>Byte 38</th>
        </tr>
    </thead>
    <tbody>
        <tr>
            <td align=center>Machine Data</td>
            <td align=center>7F</td>
            <td align=center>127</td>
            <td align=center>EF</td>
            <td align=center>239</td>
            <td align=center>8</td>
            <td align=center>uturn</td>
            <td align=center>speed * 10</td>
            <td align=center>hydLift</td>
            <td align=center>Tram</td>
            <td align=center>Geo Stop</td>
            <td align=center>***</td>
            <td align=center>SC1to8</td>
            <td align=center>SC9to16</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>Machine Config</td>
            <td align=center>7F</td>
            <td align=center>127</td>
            <td align=center>EE</td>
            <td align=center>238</td>
            <td align=center>8</td>
            <td align=center>raiseTime</td>
            <td align=center>lowerTime</td>
            <td align=center>hydEnable</td>
            <td align=center>set0</td>
            <td align=center>User1</td>
            <td align=center>User2</td>
            <td align=center>User3</td>
            <td align=center>User4</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>Pin Config</td>
            <td align=center>7F</td>
            <td align=center>127</td>
            <td align=center>EC</td>
            <td align=center>236</td>
            <td align=center>24</td>
            <td align=center>1</td>
            <td align=center>2</td>
            <td align=center>3</td>
            <td align=center>4</td>
            <td align=center>5</td>
            <td align=center>6</td>
            <td align=center>7</td>
            <td align=center>8</td>
            <td align=center>9</td>
            <td align=center>10</td>
            <td align=center>11</td>
            <td align=center>12</td>
            <td align=center>13</td>
            <td align=center>14</td>
            <td align=center>15</td>
            <td align=center>16</td>
            <td align=center>17</td>
            <td align=center>18</td>
            <td align=center>19</td>
            <td align=center>20</td>
            <td align=center>21</td>
            <td align=center>22</td>
            <td align=center>23</td>
            <td align=center>24</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>SectionDimensions</td>
            <td align=center>7E</td>
            <td align=center>126</td>
            <td align=center>EB</td>
            <td align=center>235</td>
            <td align=center>33</td>
            <td align=center>1</td>
            <td align=center>1Hi</td>
            <td align=center>2</td>
            <td align=center>2Hi</td>
            <td align=center>3</td>
            <td align=center>3Hi</td>
            <td align=center>4</td>
            <td align=center>4Hi</td>
            <td align=center>5</td>
            <td align=center>5Hi</td>
            <td align=center>6</td>
            <td align=center>6Hi</td>
            <td align=center>7</td>
            <td align=center>7Hi</td>
            <td align=center>8</td>
            <td align=center>8Hi</td>
            <td align=center>9</td>
            <td align=center>9Hi</td>
            <td align=center>10</td>
            <td align=center>10Hi</td>
            <td align=center>11</td>
            <td align=center>11Hi</td>
            <td align=center>12</td>
            <td align=center>12Hi</td>
            <td align=center>13</td>
            <td align=center>13Hi</td>
            <td align=center>14</td>
            <td align=center>14Hi</td>
            <td align=center>15</td>
            <td align=center>15Hi</td>
            <td align=center>16</td>
            <td align=center>16Hi</td>
            <td align=center>NumSec</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>From Machine</td>
            <td align=center>7B</td>
            <td align=center>123</td>
            <td align=center>ED</td>
            <td align=center>237</td>
            <td align=center>8</td>
            <td align=center>1</td>
            <td align=center>2</td>
            <td align=center>3</td>
            <td align=center>4</td>
            <td align=center>*</td>
            <td align=center>?</td>
            <td align=center>?</td>
            <td align=center>?</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>64 sections</td>
            <td align=center>7F</td>
            <td align=center>127</td>
            <td align=center>E5</td>
            <td align=center>229</td>
            <td align=center>10</td>
            <td align=center>1to8</td>
            <td align=center>9to16</td>
            <td align=center>17to24</td>
            <td align=center>25to32</td>
            <td align=center>33to40</td>
            <td align=center>41to48</td>
            <td align=center>49to56</td>
            <td align=center>57to64</td>
            <td align=center>Lspeed</td>
            <td align=center>Rspeed</td>
            <td align=center>CRC</td>
        </tr>
    </tbody>
</table>

In PGN 229, **Lspeed** and **Rspeed** are the speeds of the implement's left tip (the left edge of section 1) and right
tip (the right edge of the last section), in tenths of a metre a second, as AgOpenGPS sends them (`tool.farLeftSpeed`,
`farRightSpeed`): a rate controller or a planter drive reads them for turn compensation, as the outer tip goes faster
than the tractor in a bend and the inner one slower. Each is the tip's way over 0.1 s on the control tick, at most 1.62
times the tractor's speed, a tip standing, going backwards or slower than 0.1 m/s sent as 1 (0.1 m/s), and averaged
with 0.3 of each new sample (`ToolTipSpeeds`); a tip moved across the implement (the section widths or the tool
offset changed) or a gap over 1 s starts again from there, the first sample after it taken whole, and before the first
sample (or with no pose or no sections) both are 0. Example: a 12 m boom round a 10 m bend at 8 km/h sends 35 (3.56 m/s) on
the outside and 8 (0.89 m/s) on the inside, 22 and 22 on a straight line. Before #1094 both were the tractor's speed
in km/h × 10.


<br>
<br>

## IMU

IP = 192.168.5.121<br>
Hello = 121<br>
Port = 5121<br>
00 00 56 00 00 79<br>



<table>
    <thead>
        <tr>
            <th nowrap align=center>PGN Name</th>
            <th nowrap align=center>Src</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>PGN</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>Len</th>
            <th nowrap align=center>Byte 5</th>
            <th nowrap align=center>Byte 6</th>
            <th nowrap align=center>Byte 7</th>
            <th nowrap align=center>Byte 8</th>
            <th nowrap align=center>Byte 9</th>
            <th nowrap align=center>Byte 10</th>
            <th nowrap align=center>Byte 11</th>
            <th nowrap align=center>Byte 12</th>
            <th nowrap align=center>Byte 13</th>
        </tr>
    </thead>
    <tbody>
        <tr>
            <td align=center>From IMU</td>
            <td align=center>79</td>
            <td align=center>121</td>
            <td align=center>D3</td>
            <td align=center>211</td>
            <td align=center>8</td>
            <td align=center colspan=2>Heading</td>
            <td align=center colspan=2>Roll</td>
            <td align=center colspan=2>Gyro</td>
            <td align=center>0</td>
            <td align=center>0</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>IMU Disconnect</td>
            <td align=center>7C</td>
            <td align=center>124</td>
            <td align=center>D4</td>
            <td align=center>212</td>
            <td align=center>2</td>
            <td align=center>1</td>
            <td align=center>0</td>
            <td align=center>CRC</td>
        </tr>
    </tbody>
</table>


<br>
<br>

## GPS

IP = 192.168.5.124<br>
Hello = na<br>
Port = 5124<br>
00 00 56 00 00 7C<br>

PGN 214 below is AgIO's parsed GPS data. AgOpenWeb sends it, once per fix, to AgOpenGPS's
loopback port 15555 when Network IO's "Send corrected position" is ticked (GPS_Out reads it),
and to an ISOBUS task controller (AOG-TaskController) at its own address, port 8888, while
its heartbeat (PGN 240) is heard, ticked or not: the task controller reads the fix quality
(byte 43) from it and passes it to the implements as DDI 514.


<table>
    <thead>
        <tr>
            <th nowrap align=center>PGN Name</th>
            <th nowrap align=center>Src</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>PGN</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>Len</th>
            <th nowrap align=center>Byte 5</th>
            <th nowrap align=center>Byte 6</th>
            <th nowrap align=center>Byte 7</th>
            <th nowrap align=center>Byte 8</th>
            <th nowrap align=center>Byte 9</th>
            <th nowrap align=center>Byte 10</th>
            <th nowrap align=center>Byte 11</th>
            <th nowrap align=center>Byte 12</th>
            <th nowrap align=center>Byte 13</th>
            <th nowrap align=center>Byte 14</th>
            <th nowrap align=center>Byte 15</th>
            <th nowrap align=center>Byte 16</th>
            <th nowrap align=center>Byte 17</th>
            <th nowrap align=center>Byte 18</th>
            <th nowrap align=center>Byte 19</th>
            <th nowrap align=center>Byte 20</th>
            <th nowrap align=center>Byte 21</th>
            <th nowrap align=center>Byte 22</th>
            <th nowrap align=center>Byte 23</th>
            <th nowrap align=center>Byte 24</th>
            <th nowrap align=center>Byte 25</th>
            <th nowrap align=center>Byte 26</th>
            <th nowrap align=center>Byte 27</th>
            <th nowrap align=center>Byte 28</th>
            <th nowrap align=center>Byte 29</th>
            <th nowrap align=center>Byte 30</th>
            <th nowrap align=center>Byte 31</th>
            <th nowrap align=center>Byte 32</th>
            <th nowrap align=center>Byte 33</th>
            <th nowrap align=center>Byte 34</th>
            <th nowrap align=center>Byte 35</th>
            <th nowrap align=center>Byte 36</th>
            <th nowrap align=center>Byte 37</th>
            <th nowrap align=center>Byte 38</th>
            <th nowrap align=center>Byte 39</th>
            <th nowrap align=center>Byte 40</th>
            <th nowrap align=center>Byte 41</th>
            <th nowrap align=center>Byte 42</th>
            <th nowrap align=center>Byte 43</th>
            <th nowrap align=center>Byte 44</th>
            <th nowrap align=center>Byte 45</th>
            <th nowrap align=center>Byte 46</th>
            <th nowrap align=center>Byte 47</th>
            <th nowrap align=center>Byte 48</th>
            <th nowrap align=center>Byte 49</th>
            <th nowrap align=center>Byte 50</th>
            <th nowrap align=center>Byte 51</th>
            <th nowrap align=center>Byte 52</th>
            <th nowrap align=center>Byte 53</th>
            <th nowrap align=center>Byte 54</th>
            <th nowrap align=center>Byte 55</th>
            <th nowrap align=center>Byte 56</th>
        </tr>
    </thead>
    <tbody>
        <tr>
            <td align=center>Main Antenna</td>
            <td align=center>7C</td>
            <td align=center>124</td>
            <td align=center>D6</td>
            <td align=center>214</td>
            <td align=center>51</td>
            <td align=center colspan=8>Longitude</td>
            <td align=center colspan=8>Latitude</td>
            <td align=center colspan=4>Heading true dual</td>
            <td align=center colspan=4>Heading true</td>
            <td align=center colspan=4>Speed</td>
            <td align=center colspan=4>Roll</td>
            <td align=center colspan=4>Altitude</td>
            <td align=center colspan=2>Satellites tracked</td>
            <td align=center>Fix quality</td>
            <td align=center colspan=2>HDOP (x100)</td>
            <td align=center colspan=2>Age (x100)</td>
            <td align=center colspan=2>IMU heading</td>
            <td align=center colspan=2>IMU roll</td>
            <td align=center colspan=2>IMU pitch</td>
            <td align=center colspan=2>IMU yaw rate</td>
            <td align=center>CRC</td>
        </tr>
    </tbody>
</table>


<br>
<br>

## Tool GPS

IP = 192.168.5.125<br>
Hello = 125<br>
Port = 10000<br>
00 00 56 00 00 7D<br>


<table>
    <thead>
        <tr>
            <th nowrap align=center>PGN Name</th>
            <th nowrap align=center>Src</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>PGN</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>Len</th>
            <th nowrap align=center>Byte 5</th>
            <th nowrap align=center>Byte 6</th>
            <th nowrap align=center>Byte 7</th>
            <th nowrap align=center>Byte 8</th>
            <th nowrap align=center>Byte 9</th>
            <th nowrap align=center>Byte 10</th>
            <th nowrap align=center>Byte 11</th>
            <th nowrap align=center>Byte 12</th>
            <th nowrap align=center>Byte 13</th>
        </tr>
    </thead>
    <tbody>
        <tr>
            <td align=center>Tool Antenna</td>
            <td align=center>7D</td>
            <td align=center>125</td>
            <td align=center>D7</td>
            <td align=center>215</td>
            <td align=center></td>
            <td align=center>Tool Antenna</td>
        </tr>
    </tbody>
</table>


<br>
<br>

## GPS/IMU/WAS

IP = 192.168.5.122<br>
Hello = ?<br>
Port = 5122<br>
00 00 56 00 00 79<br>


<table>
    <thead>
        <tr>
            <th nowrap align=center>PGN Name</th>
            <th nowrap align=center>Src</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>PGN</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>Len</th>
            <th nowrap align=center>Byte 5</th>
            <th nowrap align=center>Byte 6</th>
            <th nowrap align=center>Byte 7</th>
            <th nowrap align=center>Byte 8</th>
            <th nowrap align=center>Byte 9</th>
            <th nowrap align=center>Byte 10</th>
            <th nowrap align=center>Byte 11</th>
            <th nowrap align=center>Byte 12</th>
            <th nowrap align=center>Byte 13</th>
        </tr>
    </thead>
    <tbody>
        <tr>
            <td align=center>ToAutosteer</td>
            <td align=center>79</td>
            <td align=center>122</td>
            <td align=center>F9</td>
            <td align=center>249</td>
            <td align=center>8</td>
            <td align=center>WAS_Lo</td>
            <td align=center>WAS_Hi</td>
        </tr>
    </tbody>
</table>


<br>
<br>

## Tool Steer

IP = 192.168.5.122<br>
Hello = 122<br>
Port = 5122<br>
00 00 56 00 00 7A<br>



<table>
    <thead>
        <tr>
            <th nowrap align=center>PGN Name</th>
            <th nowrap align=center>Src</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>PGN</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>Len</th>
            <th nowrap align=center>Byte 5</th>
            <th nowrap align=center>Byte 6</th>
            <th nowrap align=center>Byte 7</th>
            <th nowrap align=center>Byte 8</th>
            <th nowrap align=center>Byte 9</th>
            <th nowrap align=center>Byte 10</th>
            <th nowrap align=center>Byte 11</th>
            <th nowrap align=center>Byte 12</th>
            <th nowrap align=center>Byte 13</th>
        </tr>
    </thead>
    <tbody>
        <tr>
            <td align=center>Tool Steering</td>
            <td align=center>7F</td>
            <td align=center>127</td>
            <td align=center>E9</td>
            <td align=center>233</td>
            <td align=center>8</td>
            <td align=center>Low XTE</td>
            <td align=center>High XTE</td>
            <td align=center>Status</td>
            <td align=center>Low Veh XTE</td>
            <td align=center>High Veh XTE</td>
            <td align=center>Speed * 10</td>
            <td align=center>*</td>
            <td align=center>*</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>Tool Settings</td>
            <td align=center>7F</td>
            <td align=center>127</td>
            <td align=center>E7</td>
            <td align=center>231</td>
            <td align=center>8</td>
            <td align=center>Setting 0</td>
            <td align=center>*</td>
            <td align=center>*</td>
            <td align=center>*</td>
            <td align=center>*</td>
            <td align=center>*</td>
            <td align=center>*</td>
            <td align=center>*</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center></td>
            <td align=center></td>
            <td align=center></td>
            <td align=center></td>
            <td align=center></td>
            <td align=center></td>
            <td align=center>Bit</td>
            <td align=center>0=Invert WAS</td>
            <td align=center>1=Invert Rel</td>
            <td align=center>2=Inv Steer</td>
            <td align=center>3=Convertor</td>
            <td align=center>4=Motor Drv</td>
            <td align=center>5=Danfoss</td>
        </tr>
        <tr>
            <td align=center></td>
            <td align=center></td>
            <td align=center></td>
            <td align=center></td>
            <td align=center></td>
            <td align=center></td>
            <td align=center></td>
            <td align=center>0=off</td>
            <td align=center>0=off</td>
            <td align=center>0=off</td>
            <td align=center>0=Differential</td>
            <td align=center>0=IBT2</td>
            <td align=center>0=off</td>
        </tr>
        <tr>
            <td align=center></td>
            <td align=center></td>
            <td align=center></td>
            <td align=center></td>
            <td align=center></td>
            <td align=center></td>
            <td align=center></td>
            <td align=center>1=inv</td>
            <td align=center>1=inv</td>
            <td align=center>1=inv</td>
            <td align=center>1=Single</td>
            <td align=center>1=Cytron</td>
            <td align=center>1=on</td>
        </tr>
        <tr>
            <td align=center>From  Tool Steer</td>
            <td align=center>7A</td>
            <td align=center>122</td>
            <td align=center>E6</td>
            <td align=center>230</td>
            <td align=center>8</td>
            <td align=center>Low Actual</td>
            <td align=center>High Actual</td>
            <td align=center>Low Error</td>
            <td align=center>High Error</td>
            <td align=center>Tool PWM</td>
            <td align=center>Status</td>
            <td align=center>*</td>
            <td align=center>*</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>Switch Control</td>
            <td align=center>77</td>
            <td align=center>119</td>
            <td align=center>EA</td>
            <td align=center>234</td>
            <td align=center>8</td>
            <td align=center>Main</td>
            <td align=center>Auto Group 0</td>
            <td align=center>Auto Group 1</td>
            <td align=center>#sections</td>
            <td align=center>On Group 0</td>
            <td align=center>Off Group 0</td>
            <td align=center>On Group 1</td>
            <td align=center>Off Group 1</td>
            <td align=center>CRC</td>
        </tr>
    </tbody>
</table>


<br>
<br>

## Hello Sent To Module

<table>
    <thead>
        <tr>
            <th nowrap align=center>PGN Name</th>
            <th nowrap align=center>Src</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>PGN</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>Len</th>
            <th nowrap align=center>Byte 5</th>
            <th nowrap align=center>Byte 6</th>
            <th nowrap align=center>Byte 7</th>
            <th nowrap align=center>Byte 8</th>
        </tr>
    </thead>
    <tbody>
        <tr>
            <td align=center>Hello</td>
            <td align=center>7F</td>
            <td align=center>127</td>
            <td align=center>C8</td>
            <td align=center>200</td>
            <td align=center>3</td>
            <td align=center>Module ID</td>
            <td align=center>0</td>
            <td align=center>0</td>
            <td align=center>CRC</td>
        </tr>
    </tbody>
</table>


<br>
<br>

## Hello Reply to AgIO

<table>
    <thead>
        <tr>
            <th nowrap align=center>PGN Name</th>
            <th nowrap align=center>Src</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>PGN</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>Len</th>
            <th nowrap align=center>Byte 5</th>
            <th nowrap align=center>Byte 6</th>
            <th nowrap align=center>Byte 7</th>
            <th nowrap align=center>Byte 8</th>
            <th nowrap align=center>Byte 9</th>
            <th nowrap align=center>Byte 10</th>
        </tr>
    </thead>
    <tbody>
        <tr>
            <td align=center>Steer Reply</td>
            <td align=center>7E</td>
            <td align=center>126</td>
            <td align=center>7E</td>
            <td align=center>126</td>
            <td align=center>5</td>
            <td align=center>AngleLo</td>
            <td align=center>AngleHi</td>
            <td align=center>CountsLo</td>
            <td align=center>CountsHi</td>
            <td align=center>Switchbyte</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>Steer Reply</td>
            <td align=center>7B</td>
            <td align=center>123</td>
            <td align=center>7B</td>
            <td align=center>123</td>
            <td align=center>5</td>
            <td align=center>relayLo</td>
            <td align=center>relayHi</td>
            <td align=center>*</td>
            <td align=center>*</td>
            <td align=center>*</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>IMU Reply</td>
            <td align=center>79</td>
            <td align=center>121</td>
            <td align=center>79</td>
            <td align=center>121</td>
            <td align=center>5</td>
            <td align=center>*</td>
            <td align=center>*</td>
            <td align=center>*</td>
            <td align=center>*</td>
            <td align=center>*</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>GPS Reply</td>
            <td align=center>78</td>
            <td align=center>120</td>
            <td align=center>78</td>
            <td align=center>120</td>
            <td align=center>5</td>
            <td align=center>*</td>
            <td align=center>*</td>
            <td align=center>*</td>
            <td align=center>*</td>
            <td align=center>*</td>
            <td align=center>CRC</td>
        </tr>
    </tbody>
</table>


<br>
<br>

## From AgIO

<table>
    <thead>
        <tr>
            <th nowrap align=center>PGN Name</th>
            <th nowrap align=center>Src</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>PGN</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>Len</th>
            <th nowrap align=center>Byte 5</th>
            <th nowrap align=center>Byte 6</th>
            <th nowrap align=center>Byte 7</th>
            <th nowrap align=center>Byte 8</th>
            <th nowrap align=center>Byte 9</th>
            <th nowrap align=center>Byte 10</th>
        </tr>
    </thead>
    <tbody>
        <tr>
            <td align=center>Subnet Change</td>
            <td align=center>7F</td>
            <td align=center>127</td>
            <td align=center>C9</td>
            <td align=center>201</td>
            <td align=center>5</td>
            <td align=center>201</td>
            <td align=center>201</td>
            <td align=center>IP_One</td>
            <td align=center>IP_Two</td>
            <td align=center>IP_Three</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>Scan request</td>
            <td align=center>7F</td>
            <td align=center>127</td>
            <td align=center>CA</td>
            <td align=center>202</td>
            <td align=center>3</td>
            <td align=center>202</td>
            <td align=center>202</td>
            <td align=center>5</td>
            <td align=center>CRC</td>
        </tr>
    </tbody>
</table>


<br>
<br>

## Subnet Reply to AgIO

<table>
    <thead>
        <tr>
            <th nowrap align=center>PGN Name</th>
            <th nowrap align=center>Src</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>PGN</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>Len</th>
            <th nowrap align=center>Byte 5</th>
            <th nowrap align=center>Byte 6</th>
            <th nowrap align=center>Byte 7</th>
            <th nowrap align=center>Byte 8</th>
            <th nowrap align=center>Byte 9</th>
            <th nowrap align=center>Byte 10</th>
            <th nowrap align=center>Byte 11</th>
            <th nowrap align=center>Byte 12</th>
        </tr>
    </thead>
    <tbody>
        <tr>
            <td align=center>Subnet Steer</td>
            <td align=center>7E</td>
            <td align=center>126</td>
            <td align=center>CB</td>
            <td align=center>203</td>
            <td align=center>7</td>
            <td align=center>IP_One</td>
            <td align=center>IP_Two</td>
            <td align=center>IP_Three</td>
            <td align=center>IP_Four</td>
            <td align=center>Subnet_One</td>
            <td align=center>Subnet_Two</td>
            <td align=center>Subnet_Three</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>Subnet Machine</td>
            <td align=center>7B</td>
            <td align=center>123</td>
            <td align=center>CB</td>
            <td align=center>203</td>
            <td align=center>7</td>
            <td align=center>IP_One</td>
            <td align=center>IP_Two</td>
            <td align=center>IP_Three</td>
            <td align=center>IP_Four</td>
            <td align=center>Subnet_One</td>
            <td align=center>Subnet_Two</td>
            <td align=center>Subnet_Three</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>Subnet IMU</td>
            <td align=center>79</td>
            <td align=center>121</td>
            <td align=center>CB</td>
            <td align=center>203</td>
            <td align=center>7</td>
            <td align=center>IP_One</td>
            <td align=center>IP_Two</td>
            <td align=center>IP_Three</td>
            <td align=center>IP_Four</td>
            <td align=center>Subnet_One</td>
            <td align=center>Subnet_Two</td>
            <td align=center>Subnet_Three</td>
            <td align=center>CRC</td>
        </tr>
        <tr>
            <td align=center>Subnet GPS</td>
            <td align=center>78</td>
            <td align=center>120</td>
            <td align=center>CB</td>
            <td align=center>203</td>
            <td align=center>7</td>
            <td align=center>IP_One</td>
            <td align=center>IP_Two</td>
            <td align=center>IP_Three</td>
            <td align=center>IP_Four</td>
            <td align=center>Subnet_One</td>
            <td align=center>Subnet_Two</td>
            <td align=center>Subnet_Three</td>
            <td align=center>CRC</td>
        </tr>
    </tbody>
</table>


<br>
<br>

## Hardware message

<table>
    <thead>
        <tr>
            <th nowrap align=center>PGN Name</th>
            <th nowrap align=center>Src</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>PGN</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>Len</th>
            <th nowrap align=center>Byte 5</th>
            <th nowrap align=center>Byte 6</th>
            <th nowrap align=center>...</th>
            <th nowrap align=center>Byte n-1</th>
        </tr>
    </thead>
    <tbody>
        <tr>
            <td align=center>Hardware Message</td>
            <td align=center>7F</td>
            <td align=center>127</td>
            <td align=center>DD</td>
            <td align=center>221</td>
            <td align=center></td>
            <td align=center>Duration [s]</td>
            <td align=center>Color</td>
            <td align=center>Message</td>
            <td align=center>CRC</td>
        </tr>
    </tbody>
</table>


<br>
<br>

## ISOBUS task controller

Spoken with [AOG-TaskController](https://github.com/AgOpenGPS-Official/AOG-TaskController)
(standalone, or built into the AOW HAT daemon); its `docs/PROTOCOL.md` is the reference.
The sections themselves reach it in PGN 229 (64 sections), which AgOpenWeb sends as it sends PGN 239
(on the tick it changes, and 10 times a second unchanged) whatever the section count, only while a field is open, as AgOpenGPS with a job started; it does not
read them from PGN 254 or 239. The task controller takes the first 229 for a field opened and switches
section control on, so none goes with no field, and one with every section off goes when the field
closes (#1164).

| PGN Name | Src | PGN | Dec | Len | Byte 5 | Byte 6 | Byte 7.. | Last |
|---|---|---|---|---|---|---|---|---|
| Section heartbeat, from the task controller every 100 ms | 80 | F0 | 240 | 2 + ceil(n / 8) | bit 0: section control enabled; bits 1-3: implements connected | n = the implement's section count (0 = alive, no implement) | the implement's reported section states, section 1 in bit 0 of byte 7 | CRC |
| Section control mode, to the task controller | 7F | F1 | 241 | 1 | 1 = automatic, 0 = manual | | | CRC |
| Process data, to the task controller | 7F | F2 | 242 | 6 | DDI, low byte | DDI, high byte | the value, int32 little-endian (bytes 7-10) | CRC |
| Field name, to the task controller | 7F | F3 | 243 | n (0-248) | the open field's name, UTF-8, n bytes; none when no field is open | | | CRC |

AgOpenWeb shows the ISOBUS button while a heartbeat arrived in the last second. Tapping it
sends PGN 241 with the opposite of the reported mode, repeated every 0.5 s until the
heartbeat shows it (3 s at most), and once more when a restarted task controller comes
back with the other setting.

While the heartbeat arrives and reports an implement with sections (n > 0), the map is painted from
the implement's reported section states, matched by index, as AgOpenGPS: a section paints only when
the implement has it on, whatever its state in AgOpenWeb (the implement's own terminal, its manual
mode, a section it shuts by itself), and a section past n does not paint (#1102). AgOpenWeb's own
sections still decide the bits it sends. With no heartbeat, or n = 0 (the AOW HAT daemon's task
controller with no implement), AgOpenWeb's own sections paint.

PGN 243 goes when a field opens (its name) and closes (empty), and when a task controller is heard
after a second without a heartbeat (started after AgOpenWeb, or restarted), as AgOpenGPS
(`CISOBUS.SendFieldName`); the task controller keeps its totals per field by it. A name over
248 bytes is cut there, between two characters.

PGN 242 carries what AgOpenGPS sends (`CISOBUS.cs`), one value a datagram, to the task
controller's own address while it is heard:

| DDI | Value | When |
|---|---|---|
| 397 Actual speed | mm/s, negative in reverse | every fix, at most every 100 ms |
| 597 Total distance | the trip distance, mm | every fix, at most every 100 ms |
| 513 Guidance line deviation | the distance off the line in mm × 100 (the task controller divides by 1000 into NMEA 2000's 0.01 m) | with them, while a line is guided on |

The task controller's tractor ECU puts the speed and distance on the bus for implements that take
their speed from the tractor; PGN 242 is its only source. AgOpenGPS sends a value only when it
changes, so a task controller started while the speed is steady reads 0 until it moves; AgOpenWeb
sends speed and distance with every fix (#921). AgOpenGPS sends 32000 as the deviation with no
line; AgOpenWeb sends none.

<br>
<br>

## Corrected position

For seed monitors, rate controllers and GPS_Out. Off by default: tick "Send corrected
position" on the Network IO card. Then it is sent on every fix to the module subnet
broadcast (port 8888) and to AgIO's loopback port, 127.255.255.255:17777 (127.0.0.1 on
macOS and iOS, which don't deliver a loopback broadcast), the same as AgOpenGPS with AgIO.
The position is the antenna with antenna offset, roll and drift applied, not moved back
to the pivot (AgOpenGPS `pn.fix`); the heading is the fused vehicle heading.

| PGN Name | Src | PGN | Dec | Len | Bytes 5-12 | Bytes 13-20 | Bytes 21-28 | Byte 29 |
|---|---|---|---|---|---|---|---|---|
| Corrected position | 7F | 64 | 100 | 24 | Longitude, double | Latitude, double | Heading, degrees, double | CRC |

Doubles are little-endian. Older AgOpenGPS sent a 16-byte version without the heading.

<br>
<br>

## Rate controllers

Programs running beside the app, such as [Rate Control](https://github.com/SK21/AOG_RC),
work with it as with AgOpenGPS and AgIO, on the same computer. Close AgOpenGPS and AgIO
first: they use the same ports.

To them, on AgIO's loopback port 127.255.255.255:17777 (127.0.0.1 on macOS and iOS), as
AgOpenGPS sends every module PGN there:

| PGN | Dec | When |
|---|---|---|
| AutoSteer data (speed, sections 1-16) | 254 | Every fix |
| Machine data, 64 sections | 239, 229 | Every fix with a field open (AgOpenGPS: with a job started); 229 whatever the section count |
| Machine config (hydraulic lift times) | 238 | At start and when the machine settings change, with the module copy |
| Section dimensions | 235 | At start, when a profile is saved or loaded, and 10 s after the last edit of an unsaved layout; only if the section count or widths changed (to the module subnet too) |
| Corrected position | 100 | When ticked, see above |

The modules get 254 on every 100 Hz control tick, and 239 and 229 on the tick they change and 10
times a second unchanged (#802); the loopback copy goes at the fix rate, as AgOpenGPS's does. PGN 235 waits for the layout to be finished because a rate
controller asks the operator to accept each section layout it sees; each edit on the way
to a new layout, or a save of other settings, would ask again. The edits apply at once,
so a layout left unsaved (the panel or the page closed) is in use too: it goes out once the
section count and widths have stayed unchanged for 10 s.

| PGN Name | Src | PGN | Dec | Len | Bytes 5-36 | Byte 37 | Byte 38 |
|---|---|---|---|---|---|---|---|
| Section dimensions | 7F | EB | 235 | 33 | Widths of sections 1-16, cm, uint16 little-endian (0 past the last section) | Number of sections (as AgOpenGPS, the count even above 16) | CRC |

From them: PGN 234, Switch Control (layout in the Machine Module table above), on
AgOpenGPS's loopback port 127.0.0.1:15555, where a rate controller sends its switch box.
GPS_Out listens there too and the app's own PGN 214 goes there, so only PGN 234 is taken
from that port. Section control switch boxes on the module subnet send it to port 9999,
which works too. With a field open, it acts as AgOpenGPS's button hardware
(`DoRemoteSwitches`):

- Main bit 0, on a change: the master Auto button on, every section on Auto. Main bit 1:
  the master off, every section Off.
- An On group bit turns its section On.
- An Off group bit holds its section Off. Released with the master on Auto, an Off section
  goes back to Auto.
- With zones, the group 0 bits are zones 1-8.
- Main bit 2 marks switch hardware (level-driven switches); it isn't handled yet, and such
  a packet changes nothing.

Only the 14-byte packet is taken. Its CRC isn't checked, as in AgOpenGPS.

<br>
<br>

## Vehicle geometry

An AgOpenWeb PGN (#387): what a module may need to know about the vehicle. A steer module
estimating the wheel angle from the heading rate needs the wheelbase; a receiver with an
INS (UM981) needs the lever arm from its IMU to the antenna. Sent to the module subnet
with PGN 251/252: at start, when the vehicle settings or profile change, and when the
steer module's PGN 253 is heard again after 3 s of silence (a module that started or
restarted after the app). Modules that don't know it ignore it.

| PGN Name | Src | PGN | Dec | Len |
|---|---|---|---|---|
| Vehicle geometry | 7F | F7 | 247 | 19 |

Lengths are in cm, little-endian. Positions are measured from the pivot (the rear axle
centre): pivot = ahead of it (+) or behind it (−), offset = right of the centerline (+) or
left of it (−), height = above the ground.

| Byte | Content | Type |
|---|---|---|
| 5 | Layout version, 1. Later versions only add fields, at the end | uint8 |
| 6 | Flags. Bit 0: IMU position entered (else bytes 17-22 are 0, not a position) | uint8 |
| 7-8 | Wheelbase | uint16 |
| 9-10 | Track width | uint16 |
| 11-12 | Antenna height | uint16 |
| 13-14 | Antenna pivot | int16 |
| 15-16 | Antenna offset | int16 |
| 17-18 | IMU pivot | int16 |
| 19-20 | IMU height | uint16 |
| 21-22 | IMU offset | int16 |
| 23 | Max steer angle, degrees | uint8 |
| 24 | CRC | |

The antenna position is set in Vehicle Configuration → Vehicle, the IMU position in Vehicle Configuration → Roll.

<br>
<br>

## Nudge by machine

<table>
    <thead>
        <tr>
            <th nowrap align=center>PGN Name</th>
            <th nowrap align=center>Src</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>PGN</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>Len</th>
            <th nowrap align=center>Byte 5</th>
            <th nowrap align=center>Byte 6</th>
            <th nowrap align=center>Byte 7</th>
        </tr>
    </thead>
    <tbody>
        <tr>
            <td align=center>Nudge by Machine</td>
            <td align=center>7F</td>
            <td align=center>127</td>
            <td align=center>DE</td>
            <td align=center>222</td>
            <td align=center></td>
            <td align=center>Mask</td>
            <td align=center>Left/right</td>
            <td align=center>CRC</td>
        </tr>
    </tbody>
</table>


<br>
<br>

## Subnet Reply to AgIO

<table>
    <thead>
        <tr>
            <th nowrap align=center>Module</th>
            <th nowrap align=center>MAC</th>
            <th nowrap align=center>IP</th>
            <th nowrap align=center>IN</th>
            <th nowrap align=center>Dec</th>
            <th nowrap align=center>Out</th>
            <th nowrap align=center>Dec</th>
        </tr>
    </thead>
    <tbody>
        <tr>
            <td align=center>Steer Module</td>
            <td align=center>7E</td>
            <td align=center>126</td>
            <td align=center>FE</td>
            <td align=center>254</td>
            <td align=center>FD</td>
            <td align=center>253</td>
        </tr>
        <tr>
            <td align=center>Machine Module</td>
            <td align=center>7B</td>
            <td align=center>123</td>
            <td align=center>EF</td>
            <td align=center>239</td>
            <td align=center>ED</td>
            <td align=center>237</td>
        </tr>
        <tr>
            <td align=center>IMU Module</td>
            <td align=center>79</td>
            <td align=center>121</td>
            <td align=center></td>
            <td align=center></td>
            <td align=center>D3</td>
            <td align=center>211</td>
        </tr>
        <tr>
            <td align=center>GPS Module</td>
            <td align=center>7C</td>
            <td align=center>124</td>
            <td align=center></td>
            <td align=center></td>
            <td align=center></td>
            <td align=center></td>
        </tr>
    </tbody>
</table>
